using Microsoft.Data.Sqlite;
using ShotVault.Models;
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;

namespace ShotVault.Data
{
    /// <summary>Lightweight SQLite persistence for media items and sources.</summary>
    public class Database
    {
        private readonly string _connectionString;

        public Database(string dbPath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
            _connectionString = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
            Initialize();
        }

        private SqliteConnection Open()
        {
            var conn = new SqliteConnection(_connectionString);
            conn.Open();
            return conn;
        }

        private void Initialize()
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS media (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    FilePath TEXT NOT NULL UNIQUE,
    FileName TEXT NOT NULL,
    Kind INTEGER NOT NULL,
    Source INTEGER NOT NULL,
    GameName TEXT,
    SteamAppId TEXT,
    CreatedAt TEXT NOT NULL,
    FileSize INTEGER NOT NULL,
    IsFavorite INTEGER NOT NULL DEFAULT 0,
    Notes TEXT,
    Tags TEXT,
    EditingSoftware TEXT
);
CREATE TABLE IF NOT EXISTS sources (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Kind INTEGER NOT NULL,
    DisplayName TEXT NOT NULL,
    FolderPath TEXT NOT NULL UNIQUE,
    Recursive INTEGER NOT NULL DEFAULT 1,
    Enabled INTEGER NOT NULL DEFAULT 1
);";
            cmd.ExecuteNonQuery();

            // Migrate databases created before columns were added.
            EnsureColumn(conn, "media", "EditingSoftware", "TEXT");
        }

        /// <summary>Adds a column to a table if it does not already exist (safe schema migration).</summary>
        private static void EnsureColumn(SqliteConnection conn, string table, string column, string type)
        {
            bool exists = false;
            using (var check = conn.CreateCommand())
            {
                check.CommandText = $"PRAGMA table_info({table});";
                using var r = check.ExecuteReader();
                while (r.Read())
                {
                    if (string.Equals(r.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
            }
            if (!exists)
            {
                using var alter = conn.CreateCommand();
                alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {type};";
                alter.ExecuteNonQuery();
            }
        }

        // ---------- Media ----------

        public bool MediaExists(string filePath)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM media WHERE FilePath = $fp LIMIT 1;";
            cmd.Parameters.AddWithValue("$fp", filePath);
            return cmd.ExecuteScalar() != null;
        }

        public long InsertMedia(MediaItem item)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT OR IGNORE INTO media
                (FilePath, FileName, Kind, Source, GameName, SteamAppId, CreatedAt, FileSize, IsFavorite, Notes, Tags, EditingSoftware)
                VALUES ($fp, $fn, $k, $s, $g, $aid, $c, $sz, $fav, $notes, $tags, $edit);
                SELECT Id FROM media WHERE FilePath = $fp;";
            cmd.Parameters.AddWithValue("$fp", item.FilePath);
            cmd.Parameters.AddWithValue("$fn", item.FileName);
            cmd.Parameters.AddWithValue("$k", (int)item.Kind);
            cmd.Parameters.AddWithValue("$s", (int)item.Source);
            cmd.Parameters.AddWithValue("$g", (object?)item.GameName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$aid", (object?)item.SteamAppId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$c", item.CreatedAt.ToString("o", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$sz", item.FileSize);
            cmd.Parameters.AddWithValue("$fav", item.IsFavorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$notes", (object?)item.Notes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$tags", (object?)item.Tags ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$edit", (object?)item.EditingSoftware ?? DBNull.Value);
            var result = cmd.ExecuteScalar();
            return result == null ? 0 : Convert.ToInt64(result);
        }

        public List<MediaItem> GetAllMedia()
        {
            var list = new List<MediaItem>();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT Id, FilePath, FileName, Kind, Source, GameName, SteamAppId,
                CreatedAt, FileSize, IsFavorite, Notes, Tags, EditingSoftware FROM media ORDER BY CreatedAt DESC;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(Map(r));
            return list;
        }

        public void SetFavorite(long id, bool favorite)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE media SET IsFavorite = $f WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$f", favorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        public void UpdateGameName(long id, string? gameName)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE media SET GameName = $g WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$g", (object?)gameName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        public void UpdatePath(long id, string newPath)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE media SET FilePath = $p, FileName = $n WHERE Id = $id";
            cmd.Parameters.AddWithValue("$p", newPath);
            cmd.Parameters.AddWithValue("$n", System.IO.Path.GetFileName(newPath));
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        public void UpdateEditingSoftware(long id, string? editingSoftware)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE media SET EditingSoftware = $e WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$e", (object?)editingSoftware ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        public void UpdateNotes(long id, string? notes)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE media SET Notes = $n WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$n", (object?)notes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        public void DeleteMedia(long id)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM media WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        private static MediaItem Map(SqliteDataReader r) => new MediaItem
        {
            Id = r.GetInt64(0),
            FilePath = r.GetString(1),
            FileName = r.GetString(2),
            Kind = (MediaKind)r.GetInt32(3),
            Source = (SourceKind)r.GetInt32(4),
            GameName = r.IsDBNull(5) ? null : r.GetString(5),
            SteamAppId = r.IsDBNull(6) ? null : r.GetString(6),
            CreatedAt = DateTime.Parse(r.GetString(7), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            FileSize = r.GetInt64(8),
            IsFavorite = r.GetInt32(9) != 0,
            Notes = r.IsDBNull(10) ? null : r.GetString(10),
            Tags = r.IsDBNull(11) ? null : r.GetString(11),
            EditingSoftware = r.IsDBNull(12) ? null : r.GetString(12)
        };

        // ---------- Sources ----------

        public List<MediaSourceDefinition> GetSources()
        {
            var list = new List<MediaSourceDefinition>();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, Kind, DisplayName, FolderPath, Recursive, Enabled FROM sources ORDER BY Id;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new MediaSourceDefinition
                {
                    Id = r.GetInt64(0),
                    Kind = (SourceKind)r.GetInt32(1),
                    DisplayName = r.GetString(2),
                    FolderPath = r.GetString(3),
                    Recursive = r.GetInt32(4) != 0,
                    Enabled = r.GetInt32(5) != 0
                });
            }
            return list;
        }

        public long UpsertSource(MediaSourceDefinition s)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT INTO sources (Kind, DisplayName, FolderPath, Recursive, Enabled)
                VALUES ($k, $d, $fp, $r, $e)
                ON CONFLICT(FolderPath) DO UPDATE SET Kind = $k, DisplayName = $d, Recursive = $r;
                SELECT Id FROM sources WHERE FolderPath = $fp;";
            cmd.Parameters.AddWithValue("$k", (int)s.Kind);
            cmd.Parameters.AddWithValue("$d", s.DisplayName);
            cmd.Parameters.AddWithValue("$fp", s.FolderPath);
            cmd.Parameters.AddWithValue("$r", s.Recursive ? 1 : 0);
            cmd.Parameters.AddWithValue("$e", s.Enabled ? 1 : 0);
            var result = cmd.ExecuteScalar();
            return result == null ? 0 : Convert.ToInt64(result);
        }

        public void UpdateSourceName(long id, string name)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE sources SET DisplayName = $d WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$d", name);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        public void SetSourceEnabled(long id, bool enabled)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE sources SET Enabled = $e WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$e", enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        public void DeleteSource(long id)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM sources WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }
}
