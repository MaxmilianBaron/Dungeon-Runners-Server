using System.IO.Compression;
using DungeonRunners.Combat;
using DungeonRunners.Data;
using DungeonRunners.Database;
using DungeonRunners.Runtime;
using DungeonRunners.Gameplay;

internal static class CatalogFixture
{
    internal static void Run(string root, Action run, bool verifySharedCatalog = false)
    {
        // Resolving item modifiers may rebuild the cache. Never attach the running world's databases.
        string source = Path.Combine(Path.GetFullPath(root), "Database");
        var fixture = Directory.CreateTempSubdirectory("dr-catalog-");
        try
        {
            string database = fixture.CreateSubdirectory("Database").FullName;
            string archive = Path.Combine(source, "data.zip");
            string cache = Path.Combine(database, "cache.db");
            if (File.Exists(archive))
            {
                using var package = ZipFile.OpenRead(archive);
                foreach (string file in new[] { "authored.db", "cache.db" })
                    (package.GetEntry(file) ?? throw new InvalidDataException($"Missing {file}"))
                        .ExtractToFile(Path.Combine(database, file));
            }
            else
            {
                File.Copy(Path.Combine(source, "authored.db"), Path.Combine(database, "authored.db"));
                File.Copy(Path.Combine(source, "cache.db"), cache);
            }

            EngineRuntime.DataPath = fixture.FullName;
            if (verifySharedCatalog)
            {
                // Simulate a concurrent copy of the authored catalog during a fresh server start.
                using var reader = File.OpenRead(Path.Combine(database, "authored.db"));
                GameDatabase.Initialize();
                Console.WriteLine("PASS RuntimeMigrationWithCatalogReader");
            }
            else
                GameDatabase.Initialize();
            if (!string.Equals(GameDatabase.RuntimeDbPath, Path.Combine(database, "runtime.db"), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(GameDatabase.CacheDbPath, cache, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Catalog database must be isolated in the temporary directory");
            GCDatabase.Instance.Load();
            AuthoredGameplayCatalog.LoadAll();
            SpellDatabase.Initialize();
            ItemStatDatabase.Instance.Load();
            run();
        }
        finally
        {
            // The SQLite provider can retain native file handles until finalization on Windows.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            fixture.Delete(recursive: true);
        }
    }
}
