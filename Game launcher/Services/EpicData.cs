using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Game_launcher.Services
{
    /// <summary>Ein Eintrag aus dem Epic Games Launcher (Spiel, Zusatz oder laufende Installation).</summary>
    public sealed record EpicEntry(
        string Key, string Name, string InstallDir, string ExePath, string AppName, string CatalogId,
        string? LaunchUri, string CoverUrl, long InstallSize, bool Complete, bool Downloading, bool IsAddon, bool IsInstalled);

    /// <summary>
    /// Liest die Spieleliste des Epic Games Launchers, alt und neu.
    /// Bis Ende 2026: eine .item-Datei je Spiel unter ProgramData.
    /// Neuer Launcher: installations.jsonl unter AppData\Local\com.epicgames.eglv2 (jede spätere Zeile ersetzt die frühere).
    /// </summary>
    public static class EpicData
    {
        public static string DefaultDataDir()
        {
            try
            {
                if (Registry.GetValue(@"HKEY_CURRENT_USER\SOFTWARE\Epic Games\EpicGamesLauncher", "AppDataPath", null) is string path && Directory.Exists(path))
                    return path;
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2");
        }

        public static string DefaultOldManifestDir()
            => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");

        /// <summary>Wo die .exe des Epic Games Launchers liegt. Null, wenn nicht gefunden.</summary>
        public static string? LauncherExe()
        {
            var candidates = new List<string>();
            try
            {
                // "C:\...\EpicGamesLauncher.exe" %1
                if (Registry.GetValue(@"HKEY_CLASSES_ROOT\com.epicgames.launcher\shell\open\command", "", null) is string command)
                {
                    var parts = command.Split('"');
                    if (parts.Length > 2) candidates.Add(parts[1]);
                }
            }
            catch { }

            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Epic Games", "Launcher", "EpicGamesLauncher.exe"));
            foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
                foreach (string bits in new[] { "Win64", "Win32" })
                    candidates.Add(Path.Combine(Environment.GetFolderPath(special), "Epic Games", "Launcher", "Portal", "Binaries", bits, "EpicGamesLauncher.exe"));

            return candidates.FirstOrDefault(File.Exists);
        }

        public static List<EpicEntry> Read(string dataDir, string oldManifestDir)
        {
            var result = new List<EpicEntry>();
            try { ReadNew(dataDir, result); }
            catch { }
            try { ReadOld(oldManifestDir, result); }
            catch { }
            return result;
        }

        private static void ReadNew(string dataDir, List<EpicEntry> result)
        {
            string file = Path.Combine(dataDir, "installations.jsonl");
            if (!File.Exists(file)) return;

            var records = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in ReadShared(file).Split('\n'))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    string id = Text(root, "installationId");
                    if (id.Length == 0) continue;   // Kopfzeile

                    // Eine Zeile ohne Ordner nimmt den Eintrag wieder heraus
                    if (Text(root, "dir").Length == 0) records.Remove(id);
                    else records[id] = root.Clone();
                }
                catch { }   // halb geschriebene Zeile
            }
            if (records.Count == 0) return;

            var catalog = ReadCatalog(Path.Combine(dataDir, "cache", "prod", "catalog-cache.json"));
            string queue = ReadShared(Path.Combine(dataDir, "download", "queue.json"));

            foreach (var (id, record) in records)
            {
                string dir = Path.GetFullPath(Text(record, "dir"));
                string ns = Text(record, "namespace");
                string item = Text(record, "itemId");
                string app = Text(record, "artifactId");
                bool complete = record.TryGetProperty("complete", out var done) && done.ValueKind == JsonValueKind.True;
                catalog.TryGetValue(item, out var info);

                string name = info.Title ?? string.Empty;
                if (name.Length == 0) name = Path.GetFileName(dir.TrimEnd('\\'));

                // Fortnite & Co. nennen die Startdatei nur im Manifest im Spielordner
                string exe = Text(record, "launchExecutable");
                if (exe.Length == 0) exe = LaunchExeFromManifest(Path.Combine(dir, ".egstore", id + ".manifest"));
                string exePath = exe.Length == 0 ? string.Empty : Path.GetFullPath(Path.Combine(dir, exe));

                // Wartet nur ein Update, ist das Spiel trotzdem da
                bool updatePending = Text(record, "pendingVersion").Length > 0;
                bool queued = queue.Contains(id, StringComparison.OrdinalIgnoreCase) || (app.Length > 0 && queue.Contains(app, StringComparison.OrdinalIgnoreCase));

                result.Add(new EpicEntry(
                    Key: file + "|" + id,
                    Name: name,
                    InstallDir: dir,
                    ExePath: exePath,
                    AppName: app,
                    CatalogId: item,
                    LaunchUri: app.Length == 0 ? null
                        : $"com.epicgames.launcher://apps/{Uri.EscapeDataString($"{ns}:{item}:{app}")}?action=launch&silent=true",
                    CoverUrl: info.Cover ?? string.Empty,
                    InstallSize: InstallSizeOf(Path.Combine(dataDir, "cache", "manifest-summaries", id + ".json")),
                    Complete: complete,
                    Downloading: !complete && queued,
                    IsAddon: Text(record, "parentInstallationId").Length > 0 || info.IsEngine,
                    IsInstalled: (complete || updatePending) && exePath.Length > 0 && File.Exists(exePath)));
            }
        }

        private static void ReadOld(string manifestDir, List<EpicEntry> result)
        {
            if (!Directory.Exists(manifestDir)) return;
            var known = result.Select(r => r.AppName).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (string file in Directory.EnumerateFiles(manifestDir, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(ReadShared(file));
                    var root = doc.RootElement;
                    string app = Text(root, "AppName");
                    if (app.Length > 0 && known.Contains(app)) continue;

                    string dir = Text(root, "InstallLocation");
                    string name = Text(root, "DisplayName");
                    string exe = Text(root, "LaunchExecutable");
                    bool incomplete = root.TryGetProperty("bIsIncompleteInstall", out var flag) && flag.ValueKind == JsonValueKind.True;
                    string exePath = dir.Length == 0 || exe.Length == 0 ? string.Empty : Path.Combine(dir, exe);
                    long size = root.TryGetProperty("InstallSize", out var s) && s.TryGetInt64(out long parsed) ? parsed : 0;

                    result.Add(new EpicEntry(
                        Key: file,
                        Name: name,
                        InstallDir: dir,
                        ExePath: exePath,
                        AppName: app,
                        CatalogId: Text(root, "CatalogItemId"),
                        LaunchUri: app.Length == 0 ? null : $"com.epicgames.launcher://apps/{app}?action=launch&silent=true",
                        CoverUrl: string.Empty,
                        InstallSize: size,
                        Complete: !incomplete,
                        Downloading: incomplete,
                        IsAddon: false,
                        IsInstalled: !incomplete && name.Length > 0 && exePath.Length > 0 && File.Exists(exePath)));
                }
                catch { }
            }
        }

        /// <summary>Titel und Hochformat-Cover je Katalog-Nummer.</summary>
        private static Dictionary<string, (string? Title, string? Cover, bool IsEngine)> ReadCatalog(string file)
        {
            var map = new Dictionary<string, (string?, string?, bool)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(file)) return map;
                using var doc = JsonDocument.Parse(ReadShared(file));
                if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object) return map;

                foreach (var entry in items.EnumerateObject())
                {
                    if (!entry.Value.TryGetProperty("item", out var item)) continue;

                    string? cover = null;
                    if (item.TryGetProperty("keyImages", out var images) && images.ValueKind == JsonValueKind.Array)
                        foreach (string wanted in new[] { "DieselGameBoxTall", "OfferImageTall", "Thumbnail" })
                        {
                            cover = images.EnumerateArray().Where(i => Text(i, "type") == wanted).Select(i => Text(i, "url")).FirstOrDefault(u => u.Length > 0);
                            if (cover != null) break;
                        }

                    bool engine = item.TryGetProperty("categories", out var categories) && categories.ValueKind == JsonValueKind.Array
                        && categories.EnumerateArray().Any(c => Text(c, "path").StartsWith("engines", StringComparison.OrdinalIgnoreCase));

                    string title = Text(item, "title");
                    map[entry.Name] = (title.Length > 0 ? title : null, cover, engine);
                }
            }
            catch { }
            return map;
        }

        private static long InstallSizeOf(string summaryFile)
        {
            try
            {
                if (!File.Exists(summaryFile)) return 0;
                using var doc = JsonDocument.Parse(ReadShared(summaryFile));
                return doc.RootElement.TryGetProperty("installSize", out var size) && size.TryGetInt64(out long parsed) ? parsed : 0;
            }
            catch { return 0; }
        }

        /// <summary>
        /// Startdatei aus Epics gepacktem Manifest: Kopf (Kennung, Kopflänge, Größen, Prüfsumme, Packart), danach
        /// die Angaben zum Spiel als erster Block. Leer, wenn die Datei nicht so aufgebaut ist.
        /// </summary>
        private static string LaunchExeFromManifest(string file)
        {
            try
            {
                if (!File.Exists(file)) return string.Empty;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var header = new BinaryReader(stream);
                if (header.ReadUInt32() != 0x44BEC00C) return string.Empty;
                int headerSize = header.ReadInt32();
                stream.Position = 8 + 4 + 4 + 20;
                bool packed = (header.ReadByte() & 1) != 0;
                stream.Position = headerSize;

                using var body = new BinaryReader(packed ? new ZLibStream(stream, CompressionMode.Decompress) : (Stream)stream);
                body.ReadUInt32();   // Blocklänge
                body.ReadByte();     // Blockversion
                body.ReadInt32();    // Manifestversion
                body.ReadByte();     // nur Dateien?
                body.ReadInt32();    // App-Nummer
                ReadManifestString(body);   // App-Name
                ReadManifestString(body);   // Version
                return ReadManifestString(body);
            }
            catch { return string.Empty; }
        }

        private static string ReadManifestString(BinaryReader reader)
        {
            int length = reader.ReadInt32();   // mit Nullzeichen, negativ = UTF-16
            if (length == 0) return string.Empty;
            if (length > 4096 || length < -4096) throw new InvalidDataException();
            var encoding = length < 0 ? Encoding.Unicode : Encoding.UTF8;
            int bytes = length < 0 ? -length * 2 : length;
            return encoding.GetString(reader.ReadBytes(bytes)).TrimEnd('\0');
        }

        private static string ReadShared(string file)
        {
            try
            {
                if (!File.Exists(file)) return string.Empty;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch { return string.Empty; }
        }

        private static string Text(JsonElement element, string property)
            => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
    }
}
