// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using Microsoft.EntityFrameworkCore;

namespace MissionControl.Api.Infrastructure;

/// <summary>
/// Columns added to tables after a file was made. EnsureCreated leaves an existing file alone, so each is added at
/// startup when it is missing, idempotently, as <see cref="LocalUsers"/> does for its own table.
/// </summary>
public static class Columns
{
    /// <summary>Adds <paramref name="column"/> to <paramref name="table"/> unless it has it. Both are names this code gives, never input.</summary>
    public static void Add(BuilderDb db, string table, string column, string type)
    {
        var connection = db.Database.GetDbConnection();
        var opened = connection.State != System.Data.ConnectionState.Open;
        if (opened)
            connection.Open();
        try
        {
            using var count = connection.CreateCommand();
            count.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'";
            if (Convert.ToInt64(count.ExecuteScalar()) > 0)
                return;
            using var alter = connection.CreateCommand();
            alter.CommandText = $"""ALTER TABLE "{table}" ADD COLUMN "{column}" {type}""";
            alter.ExecuteNonQuery();
        }
        finally
        {
            if (opened)
                connection.Close();
        }
    }
}

/// <summary>What the scenarios table gained after a file was made.</summary>
public static class ScenarioTable
{
    public static void Prepare(BuilderDb db)
    {
        // The scenario's version, and whether its Chronicle record is behind, under the names BuilderDb maps them to.
        Columns.Add(db, "Scenarios", "ReleasedVersion", "INTEGER NULL");
        Columns.Add(db, "Scenarios", "ReleasePending", "INTEGER NOT NULL DEFAULT 0");
        Columns.Add(db, "Scenarios", "ChronicleSynced", "TEXT NULL");
        Columns.Add(db, "Scenarios", "ChronicleError", "TEXT NULL");
        Columns.Add(db, "Scenarios", "ChronicleRefused", "INTEGER NOT NULL DEFAULT 0");
        Columns.Add(db, "Scenarios", "ChronicleNotes", "TEXT NULL");
        // What goes up with every change to the scenario, for the Chronicle sync and the Execute guard to compare.
        Columns.Add(db, "Scenarios", "Revision", "INTEGER NOT NULL DEFAULT 0");
        Columns.Add(db, "Scenarios", "GraySpaceDeployment", "TEXT NULL");
        Columns.Add(db, "Scenarios", "GraySpaceRemoving", "INTEGER NOT NULL DEFAULT 0");
        Columns.Add(db, "Scenarios", "PlayerView", "INTEGER NOT NULL DEFAULT 1");
        // The password GraySpace gives the core's containers in the deployments Mission Control makes.
        Columns.Add(db, "GraySpaceConnections", "RouterPassword", "TEXT NULL");
    }
}

/// <summary>What citations added: the passages an answer or a proposal cites, and where a source's pages and headings start.</summary>
public static class CitationColumns
{
    public static void Prepare(BuilderDb db)
    {
        Columns.Add(db, "Decisions", "Citations", "TEXT NULL");
        Columns.Add(db, "Proposals", "Citations", "TEXT NULL");
        Columns.Add(db, "Sources", "PageStarts", "TEXT NULL");
        Columns.Add(db, "Sources", "HeadingStarts", "TEXT NULL");
    }
}
