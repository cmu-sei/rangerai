// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace ScenarioBuilder.Api.Infrastructure;

/// <summary>
/// A Local mode user. Usernames are unique whatever their case. The security stamp changes with the password, which ends
/// the user's other sessions.
/// </summary>
public sealed record LocalUser(
    string Username,
    string? DisplayName,
    string PasswordHash,
    IReadOnlyList<string> Roles,
    bool Disabled,
    int FailedSignIns,
    DateTimeOffset? LockedUntil,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSignInAt,
    string SecurityStamp = "");

/// <summary>A user as the users page shows them: never the password hash or stamp.</summary>
public sealed record LocalUserView(
    string Username,
    string? DisplayName,
    IReadOnlyList<string> Roles,
    bool Disabled,
    bool LockedOut,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSignInAt)
{
    public static LocalUserView Of(LocalUser user) =>
        new(user.Username, user.DisplayName, user.Roles, user.Disabled, user.LockedUntil > DateTimeOffset.UtcNow, user.CreatedAt, user.LastSignInAt);
}

public enum PasswordChange
{
    Changed,
    WrongPassword,
    TooShort
}

/// <summary>What an administrator's change to a user came to.</summary>
public enum UserChange
{
    Done,
    NotFound,
    Exists,
    TooShort,
    BadUsername,

    /// <summary>It would leave no enabled Administrator, and nobody could manage users again.</summary>
    LastAdministrator
}

/// <summary>
/// Local mode's users, in a <c>users</c> table in the same SQLite file as the app's own data. Passwords are hashed with
/// ASP.NET Core's <see cref="PasswordHasher{TUser}"/>. Repeated failures lock a user out for a while; a failure never says
/// whether the username exists. There is always at least one enabled Administrator.
/// </summary>
public sealed class LocalUsers(string connectionString, IOptions<LoginOptions> login, ILogger<LocalUsers> logger)
{
    private static readonly PasswordHasher<LocalUser> Hasher = new();

    /// <summary>Checked against when the username doesn't exist, so a miss takes as long as a wrong password.</summary>
    private static readonly string NobodysHash = Hasher.HashPassword(null!, Guid.NewGuid().ToString());

    private const string Columns =
        "username, display_name, password_hash, roles, disabled, failed_sign_ins, locked_until, created_at, last_sign_in_at, security_stamp";

    private readonly Lock gate = new();

    private LocalLoginOptions Settings => login.Value.Local;

    /// <summary>
    /// Run at startup in Local mode: makes the table, and the first administrator when it's empty. With an empty table and no
    /// <c>Authorization:Local:AdminPassword</c>, nobody could sign in, so startup stops. With
    /// <c>Authorization:Local:RecoverAdmin</c> true, the admin's password is set to AdminPassword again, and the admin is
    /// enabled, unlocked and an Administrator: the way back in when the password is lost.
    /// </summary>
    public void Prepare()
    {
        using (var db = Open())
        {
            using (var create = db.CreateCommand())
            {
                create.CommandText = """
                    CREATE TABLE IF NOT EXISTS users (
                        username TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
                        display_name TEXT,
                        password_hash TEXT NOT NULL,
                        roles TEXT NOT NULL DEFAULT '[]',
                        disabled INTEGER NOT NULL DEFAULT 0,
                        failed_sign_ins INTEGER NOT NULL DEFAULT 0,
                        locked_until TEXT,
                        created_at TEXT NOT NULL,
                        last_sign_in_at TEXT,
                        security_stamp TEXT NOT NULL DEFAULT '');
                    """;
                create.ExecuteNonQuery();
            }
            // A table from before the security stamp gets the column.
            using var columns = db.CreateCommand();
            columns.CommandText = "SELECT COUNT(*) FROM pragma_table_info('users') WHERE name = 'security_stamp'";
            if (Convert.ToInt32(columns.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
            {
                using var alter = db.CreateCommand();
                alter.CommandText = "ALTER TABLE users ADD COLUMN security_stamp TEXT NOT NULL DEFAULT ''";
                alter.ExecuteNonQuery();
            }
        }
        if (Count() == 0)
        {
            if (string.IsNullOrEmpty(Settings.AdminPassword))
                throw new InvalidOperationException(
                    "Authorization:Mode is Local and there are no users yet, but Authorization:Local:AdminPassword isn't set. Set it " +
                    "(and Authorization:Local:AdminUsername, default admin) to create the first administrator.");
            Insert(Settings.AdminUsername, Settings.AdminPassword, [AppRoles.Administrator], null);
            logger.LogInformation("Created the first administrator, {User}, from Authorization:Local.", Settings.AdminUsername);
            return;
        }
        if (Settings.RecoverAdmin)
            Recover();
    }

    private void Recover()
    {
        if (string.IsNullOrEmpty(Settings.AdminPassword))
            throw new InvalidOperationException(
                "Authorization:Local:RecoverAdmin is true but Authorization:Local:AdminPassword isn't set. Set the password to give " +
                "the administrator, start once, then remove RecoverAdmin.");
        lock (gate)
        {
            var existing = Find(Settings.AdminUsername);
            if (existing is null)
            {
                Insert(Settings.AdminUsername, Settings.AdminPassword, [AppRoles.Administrator], null);
            }
            else
            {
                var user = existing with
                {
                    Disabled = false,
                    FailedSignIns = 0,
                    LockedUntil = null,
                    Roles = AppRoles.Of([.. existing.Roles, AppRoles.Administrator]),
                    SecurityStamp = NewStamp()
                };
                Save(user with { PasswordHash = Hasher.HashPassword(user, Settings.AdminPassword) });
            }
        }
        logger.LogWarning(
            "Authorization:Local:RecoverAdmin is on: {User} has the password from Authorization:Local:AdminPassword, and is enabled, " +
            "unlocked and an Administrator. Remove RecoverAdmin now, or every restart does this again.", Settings.AdminUsername);
    }

    public int Count()
    {
        using var db = Open();
        using var count = db.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM users";
        return Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public LocalUser? Find(string username)
    {
        using var db = Open();
        using var read = db.CreateCommand();
        read.CommandText = $"SELECT {Columns} FROM users WHERE username = $username";
        read.Parameters.AddWithValue("$username", username.Trim());
        using var row = read.ExecuteReader();
        return row.Read() ? Read(row) : null;
    }

    public IReadOnlyList<LocalUser> List()
    {
        using var db = Open();
        using var read = db.CreateCommand();
        read.CommandText = $"SELECT {Columns} FROM users ORDER BY username COLLATE NOCASE";
        using var row = read.ExecuteReader();
        var users = new List<LocalUser>();
        while (row.Read())
            users.Add(Read(row));
        return users;
    }

    /// <summary>A new user with these roles. For tests and seeding; the users page goes through <see cref="Create"/>.</summary>
    public LocalUser Add(string username, string password, IEnumerable<string> roles, string? displayName = null)
    {
        lock (gate)
            return Insert(username, password, roles, displayName);
    }

    /// <summary>An administrator adds a user.</summary>
    public UserChange Create(string username, string password, IEnumerable<string> roles, string? displayName)
    {
        var name = username.Trim();
        if (name.Length == 0 || name.Length > 100 || name.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            return UserChange.BadUsername;
        if (password.Length < Settings.MinPasswordLength)
            return UserChange.TooShort;
        lock (gate)
        {
            if (Find(name) is not null)
                return UserChange.Exists;
            Insert(name, password, roles, displayName);
            return UserChange.Done;
        }
    }

    /// <summary>An administrator changes a user's name, roles or whether they're disabled. Null leaves a field as it is.</summary>
    public UserChange Update(string username, string? displayName, IEnumerable<string>? roles, bool? disabled)
    {
        lock (gate)
        {
            if (Find(username) is not { } user)
                return UserChange.NotFound;
            var changed = user with
            {
                DisplayName = displayName is null ? user.DisplayName : displayName.Trim() is { Length: > 0 } d ? d : null,
                Roles = roles is null ? user.Roles : AppRoles.Of(roles),
                Disabled = disabled ?? user.Disabled
            };
            if (LeavesNoAdministrator(user, changed))
                return UserChange.LastAdministrator;
            // Losing a role or being disabled ends the user's sessions, so they can't go on with what they had.
            if (changed.Disabled || user.Roles.Except(changed.Roles).Any())
                changed = changed with { SecurityStamp = NewStamp() };
            Save(changed);
            return UserChange.Done;
        }
    }

    /// <summary>An administrator sets a user's password. It unlocks them and ends their sessions.</summary>
    public UserChange ResetPassword(string username, string password)
    {
        if (password.Length < Settings.MinPasswordLength)
            return UserChange.TooShort;
        lock (gate)
        {
            if (Find(username) is not { } user)
                return UserChange.NotFound;
            Save(user with
            {
                PasswordHash = Hasher.HashPassword(user, password),
                FailedSignIns = 0,
                LockedUntil = null,
                SecurityStamp = NewStamp()
            });
            return UserChange.Done;
        }
    }

    public void SetDisabled(string username, bool disabled)
    {
        lock (gate)
        {
            if (Find(username) is { } user)
                Save(user with { Disabled = disabled, SecurityStamp = disabled ? NewStamp() : user.SecurityStamp });
        }
    }

    /// <summary>Removes a user, unless they're the last enabled Administrator.</summary>
    public UserChange Remove(string username)
    {
        lock (gate)
        {
            if (Find(username) is not { } user)
                return UserChange.NotFound;
            if (LeavesNoAdministrator(user, null))
                return UserChange.LastAdministrator;
            using var db = Open();
            using var delete = db.CreateCommand();
            delete.CommandText = "DELETE FROM users WHERE username = $username";
            delete.Parameters.AddWithValue("$username", user.Username);
            delete.ExecuteNonQuery();
            return UserChange.Done;
        }
    }

    /// <summary>The user, if the password is theirs and they may sign in now; null for any refusal, whatever the reason.</summary>
    public LocalUser? SignIn(string username, string password)
    {
        lock (gate)
        {
            var user = username.Trim().Length > 0 ? Find(username) : null;
            var now = DateTimeOffset.UtcNow;
            if (user is null || user.Disabled || user.LockedUntil > now)
            {
                Hasher.VerifyHashedPassword(null!, NobodysHash, password);
                return null;
            }
            var result = Hasher.VerifyHashedPassword(user, user.PasswordHash, password);
            if (result == PasswordVerificationResult.Failed)
            {
                var failed = (user.LockedUntil is null ? user.FailedSignIns : 0) + 1;
                Save(failed >= Math.Max(Settings.MaxFailedSignIns, 1)
                    ? user with { FailedSignIns = 0, LockedUntil = now.AddMinutes(Settings.LockoutMinutes) }
                    : user with { FailedSignIns = failed, LockedUntil = null });
                if (failed >= Settings.MaxFailedSignIns)
                    logger.LogWarning("Locked {User} out for {Minutes} minutes after {Failures} failed sign-ins.", user.Username, Settings.LockoutMinutes, failed);
                return null;
            }
            user = user with
            {
                FailedSignIns = 0,
                LockedUntil = null,
                LastSignInAt = now,
                PasswordHash = result == PasswordVerificationResult.SuccessRehashNeeded ? Hasher.HashPassword(user, password) : user.PasswordHash,
                SecurityStamp = user.SecurityStamp.Length > 0 ? user.SecurityStamp : NewStamp()
            };
            Save(user);
            return user;
        }
    }

    /// <summary>A user changes their own password. Their other sessions end; the caller signs the current one in again.</summary>
    public PasswordChange ChangePassword(string username, string current, string next)
    {
        lock (gate)
        {
            var user = Find(username);
            if (user is null || Hasher.VerifyHashedPassword(user, user.PasswordHash, current) == PasswordVerificationResult.Failed)
                return PasswordChange.WrongPassword;
            if (next.Length < Settings.MinPasswordLength)
                return PasswordChange.TooShort;
            Save(user with { PasswordHash = Hasher.HashPassword(user, next), SecurityStamp = NewStamp() });
            return PasswordChange.Changed;
        }
    }

    private bool LeavesNoAdministrator(LocalUser before, LocalUser? after)
    {
        static bool Admin(LocalUser u) => !u.Disabled && u.Roles.Contains(AppRoles.Administrator);
        if (!Admin(before) || (after is not null && Admin(after)))
            return false;
        return !List().Any(u => !string.Equals(u.Username, before.Username, StringComparison.OrdinalIgnoreCase) && Admin(u));
    }

    private LocalUser Insert(string username, string password, IEnumerable<string> roles, string? displayName)
    {
        var name = username.Trim();
        if (name.Length == 0)
            throw new ArgumentException("A user needs a username.", nameof(username));
        var user = new LocalUser(name, displayName, "", AppRoles.Of(roles), false, 0, null, DateTimeOffset.UtcNow, null, NewStamp());
        user = user with { PasswordHash = Hasher.HashPassword(user, password) };
        using var db = Open();
        using var insert = db.CreateCommand();
        insert.CommandText = """
            INSERT INTO users (username, display_name, password_hash, roles, disabled, failed_sign_ins, created_at, security_stamp)
            VALUES ($username, $display, $hash, $roles, 0, 0, $created, $stamp)
            """;
        insert.Parameters.AddWithValue("$username", user.Username);
        insert.Parameters.AddWithValue("$display", (object?)user.DisplayName ?? DBNull.Value);
        insert.Parameters.AddWithValue("$hash", user.PasswordHash);
        insert.Parameters.AddWithValue("$roles", JsonSerializer.Serialize(user.Roles));
        insert.Parameters.AddWithValue("$created", user.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        insert.Parameters.AddWithValue("$stamp", user.SecurityStamp);
        insert.ExecuteNonQuery();
        return user;
    }

    private void Save(LocalUser user)
    {
        using var db = Open();
        using var update = db.CreateCommand();
        update.CommandText = """
            UPDATE users SET display_name = $display, password_hash = $hash, roles = $roles, disabled = $disabled,
                failed_sign_ins = $failed, locked_until = $locked, last_sign_in_at = $last, security_stamp = $stamp
            WHERE username = $username
            """;
        update.Parameters.AddWithValue("$username", user.Username);
        update.Parameters.AddWithValue("$display", (object?)user.DisplayName ?? DBNull.Value);
        update.Parameters.AddWithValue("$hash", user.PasswordHash);
        update.Parameters.AddWithValue("$roles", JsonSerializer.Serialize(user.Roles));
        update.Parameters.AddWithValue("$disabled", user.Disabled ? 1 : 0);
        update.Parameters.AddWithValue("$failed", user.FailedSignIns);
        update.Parameters.AddWithValue("$locked", (object?)user.LockedUntil?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        update.Parameters.AddWithValue("$last", (object?)user.LastSignInAt?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        update.Parameters.AddWithValue("$stamp", user.SecurityStamp);
        update.ExecuteNonQuery();
    }

    private static LocalUser Read(SqliteDataReader row) =>
        new(
            row.GetString(0),
            row.IsDBNull(1) ? null : row.GetString(1),
            row.GetString(2),
            JsonSerializer.Deserialize<string[]>(row.GetString(3)) ?? [],
            row.GetInt64(4) != 0,
            row.GetInt32(5),
            Time(row, 6),
            Time(row, 7) ?? DateTimeOffset.MinValue,
            Time(row, 8),
            row.IsDBNull(9) ? "" : row.GetString(9));

    private static string NewStamp() => Guid.NewGuid().ToString("N");

    private static DateTimeOffset? Time(SqliteDataReader row, int column) =>
        row.IsDBNull(column) ? null : DateTimeOffset.Parse(row.GetString(column), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        return db;
    }
}
