// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;

namespace Chronicle.Api.Services;

/// <summary>A member of a Chronicle record: a username and their rung on the visibility ladder.</summary>
public sealed record Member(string Username, Audience Rung);

/// <summary>
/// Who may read each Chronicle, and how far: <c>memberships(chronicle_id, username, rung)</c> in the same SQLite file as
/// the records, kept in memory too. Usernames match whatever their case. A rung is the highest audience its member reads.
/// </summary>
public sealed class MembershipStore(string connectionString)
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, Audience>> all = new();
    private readonly Lock gate = new();

    public void Load()
    {
        using var db = Open();
        using (var create = db.CreateCommand())
        {
            create.CommandText = """
                CREATE TABLE IF NOT EXISTS memberships (
                    chronicle_id TEXT NOT NULL,
                    username TEXT NOT NULL COLLATE NOCASE,
                    rung TEXT NOT NULL,
                    PRIMARY KEY (chronicle_id, username));
                """;
            create.ExecuteNonQuery();
        }
        using var read = db.CreateCommand();
        read.CommandText = "SELECT chronicle_id, username, rung FROM memberships";
        using var rows = read.ExecuteReader();
        while (rows.Read())
            if (Enum.TryParse<Audience>(rows.GetString(2), ignoreCase: true, out var rung))
                Room(rows.GetString(0))[rows.GetString(1)] = rung;
    }

    /// <summary>The record's members, designers first.</summary>
    public IReadOnlyList<Member> For(string chronicleId) =>
        all.TryGetValue(chronicleId, out var room)
            ? [.. room.Select(m => new Member(m.Key, m.Value)).OrderByDescending(m => m.Rung).ThenBy(m => m.Username, StringComparer.OrdinalIgnoreCase)]
            : [];

    public Audience? RungOf(string chronicleId, string username) =>
        all.TryGetValue(chronicleId, out var room) && room.TryGetValue(username, out var rung) ? rung : null;

    /// <summary>Adds the member, or moves them to another rung.</summary>
    public void Set(string chronicleId, string username, Audience rung)
    {
        lock (gate)
        {
            var name = Existing(chronicleId, username) ?? username.Trim();
            using var db = Open();
            using var upsert = db.CreateCommand();
            upsert.CommandText = """
                INSERT INTO memberships (chronicle_id, username, rung) VALUES ($id, $user, $rung)
                ON CONFLICT (chronicle_id, username) DO UPDATE SET rung = excluded.rung
                """;
            upsert.Parameters.AddWithValue("$id", chronicleId);
            upsert.Parameters.AddWithValue("$user", name);
            upsert.Parameters.AddWithValue("$rung", rung.ToString());
            upsert.ExecuteNonQuery();
            Room(chronicleId)[name] = rung;
        }
    }

    /// <summary>The record's members become exactly these.</summary>
    public void Replace(string chronicleId, IEnumerable<Member> members)
    {
        lock (gate)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            using (var clear = db.CreateCommand())
            {
                clear.Transaction = tx;
                clear.CommandText = "DELETE FROM memberships WHERE chronicle_id = $id";
                clear.Parameters.AddWithValue("$id", chronicleId);
                clear.ExecuteNonQuery();
            }
            var room = new ConcurrentDictionary<string, Audience>(StringComparer.OrdinalIgnoreCase);
            foreach (var member in members)
                room[member.Username.Trim()] = member.Rung;
            foreach (var (user, rung) in room)
            {
                using var insert = db.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = "INSERT INTO memberships (chronicle_id, username, rung) VALUES ($id, $user, $rung)";
                insert.Parameters.AddWithValue("$id", chronicleId);
                insert.Parameters.AddWithValue("$user", user);
                insert.Parameters.AddWithValue("$rung", rung.ToString());
                insert.ExecuteNonQuery();
            }
            tx.Commit();
            all[chronicleId] = room;
        }
    }

    public bool Remove(string chronicleId, string username)
    {
        lock (gate)
        {
            if (Existing(chronicleId, username) is not { } name)
                return false;
            using var db = Open();
            using var delete = db.CreateCommand();
            delete.CommandText = "DELETE FROM memberships WHERE chronicle_id = $id AND username = $user";
            delete.Parameters.AddWithValue("$id", chronicleId);
            delete.Parameters.AddWithValue("$user", name);
            delete.ExecuteNonQuery();
            Room(chronicleId).TryRemove(name, out _);
            return true;
        }
    }

    /// <summary>
    /// Authorization:BackfillDesigner: <paramref name="username"/> becomes the Designer of every record in
    /// <paramref name="chronicleIds"/> that has no members, so records from before memberships belong to someone.
    /// </summary>
    public int Backfill(string username, IEnumerable<string> chronicleIds)
    {
        var count = 0;
        foreach (var id in chronicleIds)
            if (For(id).Count == 0)
            {
                Set(id, username, Audience.Designer);
                count++;
            }
        return count;
    }

    private string? Existing(string chronicleId, string username) =>
        all.TryGetValue(chronicleId, out var room) ? room.Keys.FirstOrDefault(k => string.Equals(k, username.Trim(), StringComparison.OrdinalIgnoreCase)) : null;

    private ConcurrentDictionary<string, Audience> Room(string chronicleId) =>
        all.GetOrAdd(chronicleId, _ => new ConcurrentDictionary<string, Audience>(StringComparer.OrdinalIgnoreCase));

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        return db;
    }
}
