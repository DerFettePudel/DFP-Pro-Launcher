using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Game_launcher
{
    public partial class MainWindow
    {
        // ───────────────────────────── Nach dem Spiel aufräumen ─────────────────────────────
        //
        // 1) Fremd-Launcher (EA app, Ubisoft Connect, Battle.net …), die erst für das Spiel aufgegangen sind, werden
        //    30 s nach dem letzten Spiel geschlossen (Cloud-Speicher hat Zeit zum Hochladen; nie während eines Downloads).
        // 2) Hängende Absturz-Melder aus dem Spielordner (UnityCrashHandler, CrashReportClient …) werden beendet.
        //    Sie zählen auch nicht mehr als „Spiel läuft“ (siehe IsGameRunning).

        /// <summary>Anzeigename → Prozessnamen (ohne .exe). Steam wird über „-shutdown“ freundlich beendet.</summary>
        private static readonly (string Name, string[] Processes)[] ForeignLaunchers =
        {
            ("Steam", new[] { "steam" }),
            ("Epic Games Launcher", new[] { "EpicGamesLauncher" }),
            ("EA app", new[] { "EADesktop", "Origin" }),
            ("Ubisoft Connect", new[] { "UbisoftConnect", "upc" }),
            ("Battle.net", new[] { "Battle.net" }),
            ("GOG Galaxy", new[] { "GalaxyClient" }),
            ("Rockstar Games Launcher", new[] { "Launcher" }),   // nur mit „Rockstar“ im Pfad
            ("Amazon Games", new[] { "Amazon Games" }),
            ("Riot Client", new[] { "RiotClientServices", "Riot Client" }),
            ("Wargaming Game Center", new[] { "wgc" }),
            ("HoYoPlay", new[] { "HYP" }),
            ("Xbox-App", new[] { "XboxPcApp" })
        };

        // Welche Launcher liefen schon vor dem Spiel (die bleiben offen)
        private HashSet<string>? launchersBeforeGame;
        private DateTime launchersNotedAt = DateTime.MinValue;
        private readonly List<GameItem> gamesEndedForCleanup = new();
        private int afterGameCleanupRun;

        private static readonly string[] HelperExactNames =
        {
            "unitycrashhandler64", "unitycrashhandler32", "crashreportclient", "crashpad_handler", "crashhandler",
            "crashsender", "crashreporter", "crashreport", "bssndrpt", "bssndrpt64", "bugsplathd64", "bugsplat64", "bugsplat"
        };

        private static readonly string[] HelperNameParts = { "crashhandler", "crashreport", "crashpad", "crashsender", "crash_handler", "crash_reporter", "bugreport", "errorreport" };

        private static readonly string[] AntiCheatParts = { "battleye", "beservice", "easyanticheat", "eac_", "eaclauncher", "vgc", "vanguard", "faceit", "xigncode", "gameguard", "nprotect", "equ8", "ricochet", "punkbuster", "pnkbstr" };

        /// <summary>Absturz-Melder und Fehlerberichte, die nach dem Spiel offen bleiben können (nie Anti-Cheat).</summary>
        private static bool IsGameHelperProcess(string path)
        {
            string name = System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            if (AntiCheatParts.Any(name.Contains)) return false;
            return HelperExactNames.Contains(name) || HelperNameParts.Any(name.Contains);
        }

        /// <summary>
        /// Merkt sich, welche Launcher vor dem Spiel liefen. <paramref name="fromLaunch"/> = Start über den Launcher
        /// (vor Process.Start); sonst beim Erkennen eines Spiels, das außerhalb gestartet wurde.
        /// </summary>
        private void NoteLaunchersBeforeGame(bool fromLaunch)
        {
            if (activeSessions.Count > (fromLaunch ? 0 : 1)) return;   // läuft schon ein Spiel: Stand von damals behalten
            // Ein Start über den Launcher vor kurzem zählt (der Launcher des Spiels ist jetzt schon offen)
            if (!fromLaunch && launchersBeforeGame != null && DateTime.Now - launchersNotedAt < TimeSpan.FromMinutes(5)) return;

            try
            {
                launchersBeforeGame = RunningLauncherNames();
                launchersNotedAt = DateTime.Now;
            }
            catch
            {
                launchersBeforeGame = null;
            }
        }

        /// <summary>Anzeigenamen der gerade laufenden Fremd-Launcher.</summary>
        private static HashSet<string> RunningLauncherNames()
        {
            var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var processes = Process.GetProcesses();
            try
            {
                foreach (var (name, names) in ForeignLaunchers)
                {
                    foreach (var process in processes)
                    {
                        if (!names.Any(n => n.Equals(process.ProcessName, StringComparison.OrdinalIgnoreCase))) continue;
                        if (name.StartsWith("Rockstar") && !(NativeFeatures.GetProcessPath(process.Id) ?? string.Empty).Contains("Rockstar", StringComparison.OrdinalIgnoreCase)) continue;
                        running.Add(name);
                        break;
                    }
                }
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
            return running;
        }

        /// <summary>Wird aufgerufen, wenn kein Spiel mehr läuft.</summary>
        private void ScheduleAfterGameCleanup()
        {
            var ended = gamesEndedForCleanup.ToList();
            gamesEndedForCleanup.Clear();
            var before = launchersBeforeGame;
            launchersBeforeGame = null;

            bool launchers = settings.CloseLaunchersAfterGame && before != null;
            bool helpers = settings.KillGameHelpersAfterGame && ended.Count > 0;
            if (!launchers && !helpers) return;

            int run = ++afterGameCleanupRun;
            var dirs = ended.Select(g => g.InstallDir).Where(d => !string.IsNullOrEmpty(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            _ = Task.Run(async () =>
            {
                // Absturz-Melder sofort beenden
                var killed = helpers ? KillGameHelpers(dirs) : new List<string>();

                var closed = new List<string>();
                if (launchers)
                {
                    // Cloud-Speicher hochladen lassen; startet inzwischen ein Spiel, nichts anfassen
                    await Task.Delay(TimeSpan.FromSeconds(30));
                    bool stillIdle = await Dispatcher.InvokeAsync(() => activeSessions.Count == 0 && run == afterGameCleanupRun);
                    if (stillIdle) closed = CloseForeignLaunchers(before!);
                }

                if (killed.Count == 0 && closed.Count == 0) return;
                var parts = new List<string>();
                if (closed.Count > 0) parts.Add(Loc.T("Geschlossen:") + " " + string.Join(", ", closed));
                if (killed.Count > 0) parts.Add(Loc.T($"{killed.Count} hängende Prozesse beendet") + " (" + string.Join(", ", killed.Distinct(StringComparer.OrdinalIgnoreCase)) + ")");
                _ = Dispatcher.BeginInvoke(new Action(() => ShowToast("🧹", Loc.T("Nach dem Spiel aufgeräumt"), string.Join("\n", parts), 7)));
            });
        }

        /// <summary>Beendet Absturz-Melder aus den Spielordnern. Gibt die Namen der beendeten Prozesse zurück.</summary>
        private static List<string> KillGameHelpers(List<string> installDirs)
        {
            var killed = new List<string>();
            // Nur echte Spielordner: kein Laufwerk und keine Sammelordner wie „Programme“ (sonst träfe es fremde Programme)
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).TrimEnd('\\');
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86).TrimEnd('\\');
            var prefixes = installDirs
                .Select(d => d.TrimEnd('\\', '/'))
                .Where(d => d.Length > 3 && System.IO.Path.GetPathRoot(d)?.TrimEnd('\\') != d
                            && !d.Equals(pf, StringComparison.OrdinalIgnoreCase) && !d.Equals(pf86, StringComparison.OrdinalIgnoreCase))
                .Select(d => d + "\\").ToList();
            if (prefixes.Count == 0) return killed;

            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    string? path = NativeFeatures.GetProcessPath(process.Id);
                    if (string.IsNullOrEmpty(path) || !IsGameHelperProcess(path)) continue;
                    if (!prefixes.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase))) continue;
                    process.Kill();
                    killed.Add(System.IO.Path.GetFileName(path));
                }
                catch { }
                finally
                {
                    process.Dispose();
                }
            }
            return killed;
        }

        /// <summary>Schließt die Launcher, die jetzt laufen, vorher aber nicht. Läuft im Hintergrund.</summary>
        private static List<string> CloseForeignLaunchers(HashSet<string> before)
        {
            var closed = new List<string>();
            var now = RunningLauncherNames();
            var toClose = now.Where(n => !before.Contains(n)).ToList();
            if (toClose.Count == 0) return closed;

            // Nie während eines Downloads (Steam und Epic lassen sich prüfen)
            HashSet<string> downloading;
            try { downloading = ScanActiveDownloads().Values.Select(v => v.Store).ToHashSet(StringComparer.OrdinalIgnoreCase); }
            catch { downloading = new(StringComparer.OrdinalIgnoreCase); }

            IntPtr foreground = NativeFeatures.GetForegroundWindow();

            foreach (string name in toClose)
            {
                if (name == "Steam" && downloading.Contains("Steam")) continue;
                if (name == "Epic Games Launcher" && downloading.Contains("Epic Games")) continue;
                var names = ForeignLaunchers.First(l => l.Name == name).Processes;

                try
                {
                    var processes = Process.GetProcesses().Where(p => names.Any(n => n.Equals(p.ProcessName, StringComparison.OrdinalIgnoreCase))).ToList();
                    try
                    {
                        if (name.StartsWith("Rockstar"))
                            processes = processes.Where(p => (NativeFeatures.GetProcessPath(p.Id) ?? string.Empty).Contains("Rockstar", StringComparison.OrdinalIgnoreCase)).ToList();
                        if (processes.Count == 0) continue;

                        // Hat der Nutzer das Fenster gerade vorne (benutzt ihn also), offen lassen
                        if (foreground != IntPtr.Zero && processes.Any(p => { try { return p.MainWindowHandle == foreground; } catch { return false; } })) continue;

                        if (name == "Steam")
                        {
                            string? exe = LauncherExePath("Steam");
                            if (exe == null) continue;
                            Process.Start(new ProcessStartInfo(exe, "-shutdown") { UseShellExecute = true })?.Dispose();
                            closed.Add(name);
                            continue;
                        }

                        // Erst freundlich (wie das X), nach ein paar Sekunden hart: die meisten sitzen nur im Infobereich
                        foreach (var p in processes) { try { p.CloseMainWindow(); } catch { } }
                        System.Threading.Thread.Sleep(4000);
                        foreach (var p in processes)
                        {
                            try
                            {
                                p.Refresh();
                                if (!p.HasExited) p.Kill();
                            }
                            catch { }
                        }
                        closed.Add(name);
                    }
                    finally
                    {
                        foreach (var p in processes) p.Dispose();
                    }
                }
                catch { }
            }
            return closed;
        }

        // ───────────────────────────── Aufräumen: Doppelte Spiele, Reste, Installer, Caches ─────────────────────────────

        private sealed class TidyItem
        {
            public string Title = string.Empty;
            public string Detail = string.Empty;
            public string Path = string.Empty;
            public long Bytes;
            public bool Checked;
            public bool Recycle;          // in den Papierkorb (kann Spielstände enthalten)
            public string Warning = string.Empty;
            public string Blocked = string.Empty;   // nicht löschbar, Grund (z. B. Launcher läuft)
        }

        private sealed record CleanupGame(string Name, string Source, string InstallDir, string ExePath);

        private static readonly HashSet<string> LibraryNoise = new(StringComparer.OrdinalIgnoreCase)
        {
            "Launcher", "DirectXRedist", "EpicOnlineServices", "Epic Online Services", "Steamworks Shared", "Steam Controller Configs", "SteamVR", "GameSave", "Ubisoft Game Launcher",
            "_CommonRedist", "CommonRedist", "Redist", "Logs", "Cache", "Temp", "Downloads", "$RECYCLE.BIN", "System Volume Information"
        };

        private void BtnCleanupAssistant_Click(object sender, RoutedEventArgs e) => ShowCleanupAssistant();

        /// <summary>Dialog „Aufräumen“ mit vier Bereichen. <paramref name="startTab"/>: dupes, leftovers, installers, caches.</summary>
        private void ShowCleanupAssistant(string startTab = "dupes")
        {
            var games = allGames.Select(g => new CleanupGame(g.Name, g.Source, g.InstallDir ?? string.Empty, g.ExecutablePath ?? string.Empty)).ToList();
            var running = activeSessions.Keys.Select(g => g.InstallDir).Where(d => !string.IsNullOrEmpty(d)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool hidePaths = SHide(settings.StreamHidePaths);

            var dialog = CreateDialog("Aufräumen", 760, out var panel);
            var chipStyle = (Style)FindResource("ChipStyle");

            var intro = new TextBlock { Foreground = BrushSubtle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
            var tabRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            var list = new StackPanel();
            var summary = new TextBlock { Foreground = BrushSubtle, VerticalAlignment = System.Windows.VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            var delete = new System.Windows.Controls.Button { Content = Loc.T("🗑  Ausgewählte löschen"), Padding = new Thickness(20, 8, 20, 8), IsEnabled = false };
            delete.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "AccentBrush");

            string tab = startTab;
            var results = new Dictionary<string, List<TidyItem>>();
            List<List<GameItem>>? dupes = null;

            void UpdateSummary()
            {
                if (tab == "dupes")
                {
                    summary.Text = string.Empty;
                    delete.Visibility = Visibility.Collapsed;
                    return;
                }
                delete.Visibility = Visibility.Visible;
                var chosen = results.TryGetValue(tab, out var items) ? items.Where(i => i.Checked && i.Blocked.Length == 0).ToList() : new List<TidyItem>();
                summary.Text = chosen.Count == 0
                    ? Loc.T("Noch nichts ausgewählt.")
                    : Loc.T($"{chosen.Count} ausgewählt") + "  ·  " + Loc.T($"ca. {FormatBytes(chosen.Sum(i => i.Bytes))} werden frei");
                delete.IsEnabled = chosen.Count > 0;
            }

            string Shown(string path) => hidePaths ? System.IO.Path.GetFileName(path.TrimEnd('\\')) : path;

            void Rebuild()
            {
                list.Children.Clear();
                intro.Text = Loc.T(tab switch
                {
                    "dupes" => "Spiele, die du über mehrere Launcher doppelt installiert hast. Eine Version reicht meistens – die andere kannst du hier deinstallieren.",
                    "leftovers" => "Ordner von Spielen, die nicht mehr installiert sind. Sichere Funde sind schon markiert. Ordner aus „Eigene Spiele“ können Spielstände enthalten: Sie landen im Papierkorb.",
                    "installers" => "Installationsdateien (DirectX, Visual C++ & Co.), die Spiele mitbringen und nach der Installation nicht mehr brauchen. Fehlt einmal etwas, holt „Dateien prüfen“ im Launcher es zurück.",
                    _ => "Zwischenspeicher der Launcher (Browser-Cache, alte Download-Daten, Shader von deinstallierten Spielen). Sie füllen sich bei Bedarf von selbst wieder."
                });

                if (tab == "dupes")
                {
                    if (dupes == null) { list.Children.Add(new TextBlock { Text = Loc.T("Suche läuft ..."), Foreground = BrushSubtle }); UpdateSummary(); return; }
                    if (dupes.Count == 0) list.Children.Add(new TextBlock { Text = Loc.T("Keine doppelten Spiele gefunden."), Foreground = BrushSubtle });
                    foreach (var group in dupes) list.Children.Add(BuildDupeGroup(group, dialog));
                    UpdateSummary();
                    return;
                }

                if (!results.TryGetValue(tab, out var items))
                {
                    list.Children.Add(new TextBlock { Text = Loc.T("Suche läuft ..."), Foreground = BrushSubtle });
                    UpdateSummary();
                    return;
                }
                if (items.Count == 0) list.Children.Add(new TextBlock { Text = Loc.T("Nichts gefunden – hier ist schon alles sauber."), Foreground = BrushSubtle });

                foreach (var item in items.OrderByDescending(i => i.Bytes))
                {
                    var entry = item;
                    var text = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
                    text.Children.Add(new TextBlock { Text = entry.Title + "  ·  " + FormatBytes(entry.Bytes), Foreground = System.Windows.Media.Brushes.White, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                    string detail = entry.Detail + (entry.Path.Length > 0 ? "  ·  " + Shown(entry.Path) : string.Empty);
                    text.Children.Add(new TextBlock { Text = detail, Foreground = BrushSubtle, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = hidePaths ? null : entry.Path });
                    string note = entry.Blocked.Length > 0 ? entry.Blocked : entry.Warning;
                    if (note.Length > 0)
                        text.Children.Add(new TextBlock { Text = "⚠ " + note, Foreground = MakeBrush("#FBBF24"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });

                    var box = new System.Windows.Controls.CheckBox
                    {
                        Content = text,
                        IsChecked = entry.Checked && entry.Blocked.Length == 0,
                        IsEnabled = entry.Blocked.Length == 0,
                        Margin = new Thickness(0, 0, 0, 10),
                        VerticalContentAlignment = System.Windows.VerticalAlignment.Center
                    };
                    box.Checked += (s, e) => { entry.Checked = true; UpdateSummary(); };
                    box.Unchecked += (s, e) => { entry.Checked = false; UpdateSummary(); };
                    list.Children.Add(box);
                }
                UpdateSummary();
            }

            var tabs = new Dictionary<string, System.Windows.Controls.RadioButton>();
            void TabLabels()
            {
                string Count(string key) => key == "dupes"
                    ? (dupes == null ? string.Empty : $"  ({dupes.Count})")
                    : results.TryGetValue(key, out var r) ? $"  ({r.Count})" : string.Empty;
                tabs["dupes"].Content = Loc.T("Doppelte Spiele") + Count("dupes");
                tabs["leftovers"].Content = Loc.T("Reste") + Count("leftovers");
                tabs["installers"].Content = Loc.T("Installer-Dateien") + Count("installers");
                tabs["caches"].Content = Loc.T("Launcher-Caches") + Count("caches");
            }
            foreach (string key in new[] { "dupes", "leftovers", "installers", "caches" })
            {
                string value = key;
                var chip = new System.Windows.Controls.RadioButton { GroupName = "CleanupTab", Style = chipStyle, IsChecked = tab == value };
                chip.Checked += (s, e) => { tab = value; Rebuild(); };
                tabs[key] = chip;
                tabRow.Children.Add(chip);
            }
            TabLabels();

            panel.Children.Add(tabRow);
            panel.Children.Add(intro);
            panel.Children.Add(new ScrollViewer { Content = list, Height = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 14) });

            var footer = new Grid();
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footer.Children.Add(summary);
            var buttons = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0) };
            buttons.Children.Add(new System.Windows.Controls.Button { Content = Loc.T("Schließen"), Margin = new Thickness(0, 0, 10, 0), IsCancel = true });
            buttons.Children.Add(delete);
            Grid.SetColumn(buttons, 1);
            footer.Children.Add(buttons);
            panel.Children.Add(footer);

            delete.Click += async (s, e) =>
            {
                if (!results.TryGetValue(tab, out var items)) return;
                var chosen = items.Where(i => i.Checked && i.Blocked.Length == 0).ToList();
                if (chosen.Count == 0) return;

                long bytes = chosen.Sum(i => i.Bytes);
                int recycle = chosen.Count(i => i.Recycle);
                string names = string.Join("\n", chosen.Take(12).Select(i => "• " + i.Title)) + (chosen.Count > 12 ? "\n…" : string.Empty);
                string text = Loc.T($"{chosen.Count} Einträge löschen?") + "\n\n" + names + "\n\n" + Loc.T($"ca. {FormatBytes(bytes)} werden frei");
                if (recycle > 0) text += "\n" + Loc.T("Ordner, die Spielstände enthalten können, kommen in den Papierkorb.");
                if (Msg(text, "Aufräumen", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

                delete.IsEnabled = false;
                summary.Text = Loc.T("Wird gelöscht ...");
                var protectedDirs = allGames.Select(g => g.InstallDir).Where(d => !string.IsNullOrEmpty(d)).ToList();
                // Eigener STA-Thread: Der Papierkorb (Shell) kann Fehlerdialoge zeigen, das geht nicht vom Thread-Pool aus
                var done = new TaskCompletionSource<(long, int)>();
                var worker = new System.Threading.Thread(() =>
                {
                    try { done.SetResult(DeleteCleanupItems(chosen, protectedDirs)); }
                    catch (Exception ex) { done.SetException(ex); }
                }) { IsBackground = true, Name = "DFP-Aufraeumen" };
                worker.SetApartmentState(System.Threading.ApartmentState.STA);
                worker.Start();
                long freed; int failed;
                try { (freed, failed) = await done.Task; }
                catch { (freed, failed) = (0, chosen.Count); }
                items.RemoveAll(i => chosen.Contains(i) && !Directory.Exists(i.Path));
                TabLabels();
                Rebuild();
                ShowToast("🧹", Loc.T("Aufräumen"), Loc.T($"{FormatBytes(freed)} freigegeben") + (failed > 0 ? "\n" + Loc.T($"{failed} Ordner konnten nicht gelöscht werden (in Benutzung oder geschützt).") : string.Empty), 8, null, true);
            };

            Rebuild();

            // Alles im Hintergrund suchen; jeder Bereich erscheint, sobald er fertig ist
            dupes = FindDuplicateGames();
            TabLabels();
            Rebuild();
            void Start(string key, Func<List<TidyItem>> scan)
            {
                _ = Task.Run(scan).ContinueWith(task => Dispatcher.BeginInvoke(new Action(() =>
                {
                    results[key] = task.Status == TaskStatus.RanToCompletion ? task.Result : new List<TidyItem>();
                    if (!dialog.IsVisible && dialog.IsLoaded) return;
                    TabLabels();
                    if (tab == key) Rebuild();
                })));
            }
            Start("leftovers", () => ScanLeftovers(games));
            Start("installers", () => ScanInstallerFiles(games, running));
            Start("caches", () => ScanLauncherCaches());

            dialog.ShowDialog();
        }

        // ─────────── Doppelte Spiele ───────────

        private static string DuplicateKey(string name)
        {
            string clean = CleanStoreTitle(name).ToLowerInvariant();
            clean = Regex.Replace(clean, @"\b(for windows( 10)?|windows( 10)? edition|pc edition|\(pc\)|pc)\b", " ");
            return Regex.Replace(clean, @"[^\p{L}\p{N}]", string.Empty);
        }

        private List<List<GameItem>> FindDuplicateGames()
        {
            return allGames
                .Where(g => !string.IsNullOrEmpty(g.InstallDir) && Directory.Exists(g.InstallDir))
                .GroupBy(g => DuplicateKey(g.Name))
                .Where(g => g.Key.Length > 2)
                .Select(g => g.GroupBy(x => x.InstallDir, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList())
                .Where(g => g.Select(x => x.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() >= 2)
                .OrderBy(g => g[0].Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private FrameworkElement BuildDupeGroup(List<GameItem> group, Window dialog)
        {
            var box = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 12, 14, 6),
                Margin = new Thickness(0, 0, 0, 12)
            };
            box.SetResourceReference(Border.BorderBrushProperty, "CardEdgeBrush");
            box.SetResourceReference(Border.BackgroundProperty, "CardFillBrush");

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = group[0].Name, Foreground = System.Windows.Media.Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 8) });

            foreach (var game in group.OrderByDescending(g => g.LastPlayed ?? DateTime.MinValue))
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                long? size = KnownGameSize(game);
                var meta = new List<string> { Loc.T(game.Source), size.HasValue ? FormatBytes(size.Value) : Loc.T("Größe wird ermittelt ..."), LastPlayedText(game) };
                if (game.PlaySeconds >= 60 && !SHide(settings.StreamHideStats)) meta.Add(Loc.T("Spielzeit") + " " + FormatPlaytime(game.PlaySeconds));
                if (!SHide(settings.StreamHidePaths)) meta.Add(DriveOf(game).TrimEnd('\\'));
                row.Children.Add(new TextBlock { Text = string.Join("  ·  ", meta), Foreground = BrushSubtle, VerticalAlignment = System.Windows.VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });

                var remove = new System.Windows.Controls.Button { Content = Loc.T("Diese Version deinstallieren"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(12, 0, 0, 0), IsEnabled = !activeSessions.ContainsKey(game) };
                var target = game;
                remove.Click += (s, e) =>
                {
                    dialog.Close();
                    _ = UninstallGameAsync(target, false);
                };
                Grid.SetColumn(remove, 1);
                row.Children.Add(remove);
                stack.Children.Add(row);
            }

            box.Child = stack;
            return box;
        }

        // ─────────── Reste deinstallierter Spiele ───────────

        private static bool ModifiedRecently(string dir)
        {
            try
            {
                var info = new DirectoryInfo(dir);
                if (DateTime.Now - info.LastWriteTime < TimeSpan.FromHours(24)) return true;
                // Ein laufender Download schreibt in Unterordner: die oberste Ebene reicht als Stichprobe
                return info.EnumerateFileSystemInfos().Take(200).Any(f => DateTime.Now - f.LastWriteTime < TimeSpan.FromHours(24));
            }
            catch { return true; }
        }

        private static List<TidyItem> ScanLeftovers(List<CleanupGame> games)
        {
            var items = new List<TidyItem>();
            var knownDirs = games.Select(g => g.InstallDir).Concat(games.Select(g => SafeDir(g.ExePath)))
                .Where(d => d.Length > 0).Select(d => d.TrimEnd('\\')).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Was andere Programme (Epic: auch Unreal Engine) als installiert führen
            foreach (string dir in EpicInstallLocations()) knownDirs.Add(dir.TrimEnd('\\'));

            bool IsKnown(string dir)
            {
                string d = dir.TrimEnd('\\');
                string prefix = d + "\\";
                return knownDirs.Contains(d) || knownDirs.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || prefix.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase));
            }

            // 1) Steam: Ordner in steamapps\common ohne Manifest, Workshop-Inhalte und abgebrochene Downloads
            var steamSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allSteamIds = AllSteamAppIds();
            foreach (string library in SteamLibraryFolders())
            {
                var installDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var appIds = new HashSet<string>();
                try
                {
                    foreach (string acf in Directory.EnumerateFiles(library, "appmanifest_*.acf"))
                    {
                        try
                        {
                            string text = File.ReadAllText(acf);
                            var m = Regex.Match(text, "\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                            if (m.Success) installDirs.Add(m.Groups[1].Value);
                            var id = Regex.Match(System.IO.Path.GetFileName(acf), @"appmanifest_(\d+)\.acf");
                            if (id.Success) appIds.Add(id.Groups[1].Value);
                        }
                        catch { }
                    }
                }
                catch { continue; }

                string common = System.IO.Path.Combine(library, "common");
                foreach (string dir in SafeDirs(common))
                {
                    steamSeen.Add(dir);
                    string name = System.IO.Path.GetFileName(dir);
                    if (installDirs.Contains(name) || LibraryNoise.Contains(name) || IsKnown(dir) || ModifiedRecently(dir)) continue;
                    AddDirItem(items, dir, name, Loc.T("Steam: Spiel nicht mehr installiert"), true);
                }

                foreach (string dir in SafeDirs(System.IO.Path.Combine(library, "workshop", "content")))
                {
                    string id = System.IO.Path.GetFileName(dir);
                    if (allSteamIds.Contains(id) || ModifiedRecently(dir)) continue;
                    AddDirItem(items, dir, Loc.T($"Workshop-Inhalte (App {id})"), Loc.T("Steam: Spiel nicht mehr installiert"), true);
                }

                foreach (string dir in SafeDirs(System.IO.Path.Combine(library, "downloading")))
                {
                    string id = System.IO.Path.GetFileName(dir);
                    if (allSteamIds.Contains(id) || ModifiedRecently(dir)) continue;
                    AddDirItem(items, dir, Loc.T($"Abgebrochener Download (App {id})"), "Steam", true);
                }
            }

            // 2) Andere Launcher: Bibliotheksordner, in denen mindestens zwei Spiele liegen
            static string LibraryRoot(string installDir)
            {
                string dir = installDir.TrimEnd('\\');
                if (System.IO.Path.GetFileName(dir).Equals("Content", StringComparison.OrdinalIgnoreCase)) dir = SafeDir(dir);   // Xbox: …\XboxGames\Spiel\Content
                return SafeDir(dir);
            }

            var roots = games.Where(g => g.Source != "Steam" && g.InstallDir.Length > 0 && Directory.Exists(g.InstallDir))
                .GroupBy(g => LibraryRoot(g.InstallDir), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Key.Length > 3 && g.Count() >= 2)
                .Select(g => (Root: g.Key, Source: g.GroupBy(x => x.Source).OrderByDescending(x => x.Count()).First().Key))
                .ToList();
            var launcherDirs = KnownLaunchers.Select(LauncherExePath).Where(p => p != null).Select(p => SafeDir(p!)).ToList();
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            foreach (var (root, source) in roots)
            {
                if (root.Equals(pf, StringComparison.OrdinalIgnoreCase) || root.Equals(pf86, StringComparison.OrdinalIgnoreCase)) continue;
                if (root.Contains("\\steamapps\\", StringComparison.OrdinalIgnoreCase)) continue;
                bool xbox = root.EndsWith("\\XboxGames", StringComparison.OrdinalIgnoreCase);

                foreach (string dir in SafeDirs(root))
                {
                    string name = System.IO.Path.GetFileName(dir);
                    if (steamSeen.Contains(dir) || LibraryNoise.Contains(name) || name.StartsWith("UE_", StringComparison.OrdinalIgnoreCase) || name.StartsWith(".")) continue;
                    if (IsKnown(dir) || ModifiedRecently(dir)) continue;
                    if (launcherDirs.Any(l => l.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase) || l.Equals(dir, StringComparison.OrdinalIgnoreCase))) continue;
                    // Xbox: installierte Pakete und Erweiterungen (DLC) haben ein Manifest
                    if (xbox && (File.Exists(System.IO.Path.Combine(dir, "Content", "appxmanifest.xml")) || File.Exists(System.IO.Path.Combine(dir, "Content", "MicrosoftGame.config")))) continue;
                    try { if ((new DirectoryInfo(dir).Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue; } catch { continue; }

                    AddDirItem(items, dir, name, Loc.T(source) + ": " + Loc.T("gehört zu keinem installierten Spiel"), false,
                        Loc.T("Nicht ganz sicher – bitte prüfen, ob du den Ordner noch brauchst."));
                }
            }

            // 3) Eigene Spiele: Ordner ohne passendes installiertes Spiel (Spielstände!). „Gespeicherte Spiele“ bewusst nicht:
            //    Dort heißen die Ordner oft nach dem Hersteller (CD Projekt Red = Cyberpunk), das lässt sich nicht sicher zuordnen.
            var keys = games.Select(g => DuplicateKey(g.Name)).Where(k => k.Length > 2).ToList();
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            foreach (string parent in new[] { System.IO.Path.Combine(docs, "My Games") })
            {
                foreach (string dir in SafeDirs(parent))
                {
                    string name = System.IO.Path.GetFileName(dir);
                    string key = DuplicateKey(name);
                    if (key.Length < 3 || keys.Any(k => k.Contains(key) || key.Contains(k))) continue;
                    try { if ((new DirectoryInfo(dir).Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue; } catch { continue; }
                    long size = GetDirectorySize(dir);
                    if (size <= 0) continue;
                    items.Add(new TidyItem
                    {
                        Title = name,
                        Detail = Loc.T("Eigene Spiele: kein passendes Spiel installiert"),
                        Path = dir,
                        Bytes = size,
                        Recycle = true,
                        Warning = Loc.T("Kann Spielstände enthalten – kommt in den Papierkorb.")
                    });
                }
            }

            return items;
        }

        /// <summary>App-IDs aller installierten Steam-Spiele über alle Bibliotheken.</summary>
        private static HashSet<string> AllSteamAppIds()
            => SteamLibraryFolders()
                .SelectMany(library => SafeFiles(library, "appmanifest_*.acf"))
                .Select(f => Regex.Match(System.IO.Path.GetFileName(f), @"appmanifest_(\d+)\.acf"))
                .Where(m => m.Success).Select(m => m.Groups[1].Value)
                .ToHashSet();

        private static void AddDirItem(List<TidyItem> items, string dir, string title, string detail, bool preChecked, string warning = "")
        {
            long size = GetDirectorySize(dir);
            items.Add(new TidyItem { Title = title, Detail = detail, Path = dir, Bytes = Math.Max(0, size), Checked = preChecked, Warning = warning });
        }

        private static string SafeDir(string path)
        {
            try { return string.IsNullOrEmpty(path) ? string.Empty : System.IO.Path.GetDirectoryName(path.TrimEnd('\\')) ?? string.Empty; }
            catch { return string.Empty; }
        }

        private static IEnumerable<string> SafeDirs(string parent)
        {
            try { return Directory.Exists(parent) ? Directory.GetDirectories(parent) : Array.Empty<string>(); }
            catch { return Array.Empty<string>(); }
        }

        /// <summary>Installationsorte, die der Epic Games Launcher kennt (Spiele, Unreal Engine).</summary>
        private static List<string> EpicInstallLocations()
        {
            var result = new List<string>();
            string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            try
            {
                foreach (string file in SafeFiles(System.IO.Path.Combine(common, "Epic", "EpicGamesLauncher", "Data", "Manifests"), "*.item"))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(file));
                        string loc = GetJsonString(doc.RootElement, "InstallLocation");
                        if (loc.Length > 0) result.Add(System.IO.Path.GetFullPath(loc));
                    }
                    catch { }
                }
                string dat = System.IO.Path.Combine(common, "Epic", "UnrealEngineLauncher", "LauncherInstalled.dat");
                if (File.Exists(dat))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(dat));
                    if (doc.RootElement.TryGetProperty("InstallationList", out var listEl) && listEl.ValueKind == JsonValueKind.Array)
                        foreach (var el in listEl.EnumerateArray())
                        {
                            string loc = GetJsonString(el, "InstallLocation");
                            if (loc.Length > 0) result.Add(System.IO.Path.GetFullPath(loc));
                        }
                }
            }
            catch { }
            return result;
        }

        private static IEnumerable<string> SafeFiles(string dir, string pattern)
        {
            try { return Directory.Exists(dir) ? Directory.GetFiles(dir, pattern) : Array.Empty<string>(); }
            catch { return Array.Empty<string>(); }
        }

        // ─────────── Installer-Dateien in Spielordnern ───────────

        private static readonly HashSet<string> RedistFolderNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "_CommonRedist", "CommonRedist", "_Redist", "Redist", "Redists", "Redistributable", "Redistributables", "DirectX", "DirectXRedist",
            "DXRedist", "DXSETUP", "vcredist", "VCRedist", "vc_redist", "Prerequisites", "Prereqs", "_Prereqs"
        };

        private static readonly Regex RedistFile = new(@"(vc_?redist|vcredist|dxsetup|dxwebsetup|directx|dotnet|ndp\d|netfx|oalinst|physx|prereq|ue\d?prereq|vc_?runtime|windowsdesktop-runtime|xnafx|xna ?framework|msvc|vs_?redist|_redist)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static List<TidyItem> ScanInstallerFiles(List<CleanupGame> games, HashSet<string> running)
        {
            var items = new List<TidyItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var game in games)
            {
                // Xbox-Ordner sind von Windows geschützt; laufende Spiele nicht anfassen
                if (game.Source == "Xbox" || game.InstallDir.Length < 4 || running.Contains(game.InstallDir) || !Directory.Exists(game.InstallDir)) continue;
                // Verwaltet Steam selbst (würde es sofort neu laden)
                if (System.IO.Path.GetFileName(game.InstallDir.TrimEnd('\\')).Equals("Steamworks Shared", StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add(game.InstallDir)) continue;

                foreach (string dir in FindRedistFolders(game.InstallDir, 0))
                {
                    long size = GetDirectorySize(dir);
                    if (size < 1024 * 1024) continue;
                    string relative = dir.Length > game.InstallDir.Length ? dir.Substring(game.InstallDir.TrimEnd('\\').Length).TrimStart('\\') : System.IO.Path.GetFileName(dir);
                    items.Add(new TidyItem { Title = game.Name, Detail = relative, Path = dir, Bytes = size, Checked = true });
                }
            }
            return items;
        }

        private static IEnumerable<string> FindRedistFolders(string dir, int depth)
        {
            if (depth > 3) yield break;
            foreach (string sub in SafeDirs(dir))
            {
                string name = System.IO.Path.GetFileName(sub);
                if (name.Equals("__Installer", StringComparison.OrdinalIgnoreCase)) continue;   // EA app braucht ihn zum Reparieren
                if (RedistFolderNames.Contains(name) && LooksLikeRedist(sub))
                {
                    yield return sub;
                    continue;
                }
                // Unreal: Engine\Extras\Redist liegt tiefer; sonst nur Ordner mit wenigen Ebenen durchsuchen
                if (depth < 3) foreach (string found in FindRedistFolders(sub, depth + 1)) yield return found;
            }
        }

        /// <summary>Enthält nur Installer: mindestens ein bekannter Installer und keine Spieldaten (pak, dll außerhalb von Installern …).</summary>
        private static bool LooksLikeRedist(string dir)
        {
            try
            {
                var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Take(400).ToList();
                if (files.Count == 0) return false;
                bool Known(string f) => RedistFile.IsMatch(f.Substring(dir.Length));   // Name oder Unterordner verrät den Installer

                // Jedes Programm darin muss ein bekannter Installer sein (sonst könnte das Spiel etwas davon brauchen)
                var programs = files.Where(f => System.IO.Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".msi").ToList();
                if (programs.Count == 0 || !programs.All(Known)) return false;

                // DLLs nur, wenn sie zu einem Installer gehören (DirectX: dsetup*.dll)
                if (files.Any(f => System.IO.Path.GetExtension(f).Equals(".dll", StringComparison.OrdinalIgnoreCase)
                                   && !System.IO.Path.GetFileName(f).StartsWith("dsetup", StringComparison.OrdinalIgnoreCase) && !Known(f)))
                    return false;

                string[] gameData = { ".pak", ".utoc", ".ucas", ".bundle", ".assets", ".resource", ".ba2", ".bsa", ".vpk", ".forge", ".rpf", ".wad", ".pck", ".sav" };
                return !files.Any(f => gameData.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant()));
            }
            catch { return false; }
        }

        // ─────────── Launcher-Caches ───────────

        private static List<TidyItem> ScanLauncherCaches()
        {
            var items = new List<TidyItem>();
            var runningLaunchers = RunningLauncherNames();
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

            void Add(string launcher, string what, string dir, bool needsClosed = true)
            {
                if (!Directory.Exists(dir)) return;
                long size = GetDirectorySize(dir);
                if (size < 5 * 1024 * 1024) return;   // unter 5 MB lohnt nicht
                items.Add(new TidyItem
                {
                    Title = launcher + ": " + what,
                    Detail = launcher,
                    Path = dir,
                    Bytes = size,
                    Checked = true,
                    Blocked = needsClosed && runningLaunchers.Contains(launcher) ? Loc.T($"{launcher} läuft gerade – bitte erst schließen.") : string.Empty
                });
            }

            // Browser-Caches eingebauter Webseiten (CEF/Chromium) unter einem Launcher-Ordner
            void AddBrowserCaches(string launcher, string root)
            {
                if (!Directory.Exists(root)) return;
                var stack = new Stack<(string Dir, int Depth)>();
                stack.Push((root, 0));
                while (stack.Count > 0)
                {
                    var (dir, depth) = stack.Pop();
                    foreach (string sub in SafeDirs(dir))
                    {
                        string name = System.IO.Path.GetFileName(sub);
                        // Nur eindeutige Chromium/CEF-Cache-Ordner. Ein bloßes „Cache“ nur, wenn daneben typische
                        // Chromium-Ordner liegen (bei Ubisoft steckt in „cache“ z. B. auch die Lizenz-Liste)
                        bool chromiumCache = name is "Code Cache" or "GPUCache" or "BrowserCache" or "httpcache" or "DawnCache" or "DawnGraphiteCache" or "DawnWebGPUCache" or "GrShaderCache"
                            || name.StartsWith("webcache", StringComparison.OrdinalIgnoreCase)
                            || (name == "Cache" && (Directory.Exists(System.IO.Path.Combine(dir, "Code Cache")) || Directory.Exists(System.IO.Path.Combine(dir, "GPUCache"))));
                        if (chromiumCache)
                        {
                            Add(launcher, Loc.T("Browser-Cache"), sub);
                        }
                        else if (depth < 4)
                        {
                            stack.Push((sub, depth + 1));
                        }
                    }
                }
            }

            // Steam
            string? steamExe = LauncherExePath("Steam");
            if (steamExe != null)
            {
                string steam = SafeDir(steamExe);
                Add("Steam", Loc.T("Web-Cache"), System.IO.Path.Combine(steam, "appcache", "httpcache"));
                Add("Steam", Loc.T("Download-Daten (depotcache)"), System.IO.Path.Combine(steam, "depotcache"));
                Add("Steam", Loc.T("Absturzberichte"), System.IO.Path.Combine(steam, "dumps"), false);
                AddBrowserCaches("Steam", System.IO.Path.Combine(local, "Steam", "htmlcache"));

                var ids = AllSteamAppIds();
                foreach (string library in SteamLibraryFolders())
                {
                    long orphanBytes = 0;
                    foreach (string dir in SafeDirs(System.IO.Path.Combine(library, "shadercache")))
                    {
                        if (ids.Contains(System.IO.Path.GetFileName(dir))) continue;
                        long size = GetDirectorySize(dir);
                        orphanBytes += size;
                        if (size >= 5 * 1024 * 1024)
                            items.Add(new TidyItem { Title = "Steam: " + Loc.T($"Shader von deinstalliertem Spiel (App {System.IO.Path.GetFileName(dir)})"), Detail = "Steam", Path = dir, Bytes = size, Checked = true });
                    }
                    Add("Steam", Loc.T("Temporäre Dateien"), System.IO.Path.Combine(library, "temp"));
                }
            }

            // Epic
            foreach (string dir in SafeDirs(System.IO.Path.Combine(local, "EpicGamesLauncher", "Saved")))
            {
                string name = System.IO.Path.GetFileName(dir);
                if (name.StartsWith("webcache", StringComparison.OrdinalIgnoreCase)) Add("Epic Games Launcher", Loc.T("Browser-Cache"), dir);
                else if (name.Equals("Logs", StringComparison.OrdinalIgnoreCase)) Add("Epic Games Launcher", Loc.T("Protokolle"), dir);
            }

            // Übrige Launcher: nur Browser-Caches (füllen sich von selbst wieder)
            AddBrowserCaches("EA app", System.IO.Path.Combine(local, "Electronic Arts", "EA Desktop"));
            AddBrowserCaches("Ubisoft Connect", System.IO.Path.Combine(local, "Ubisoft Game Launcher"));
            Add("Ubisoft Connect", Loc.T("Web-Cache"), System.IO.Path.Combine(local, "Ubisoft Game Launcher", "cache", "http2"));   // nur http2, nicht Lizenzen/Einstellungen
            AddBrowserCaches("Battle.net", System.IO.Path.Combine(local, "Battle.net"));
            AddBrowserCaches("Battle.net", System.IO.Path.Combine(roaming, "Battle.net"));
            AddBrowserCaches("GOG Galaxy", System.IO.Path.Combine(common, "GOG.com", "Galaxy", "webcache"));
            Add("GOG Galaxy", Loc.T("Browser-Cache"), System.IO.Path.Combine(common, "GOG.com", "Galaxy", "webcache"));
            AddBrowserCaches("Rockstar Games Launcher", System.IO.Path.Combine(local, "Rockstar Games", "Launcher"));
            AddBrowserCaches("Amazon Games", System.IO.Path.Combine(local, "Amazon Games"));
            AddBrowserCaches("Riot Client", System.IO.Path.Combine(local, "Riot Games", "Riot Client"));

            // Doppelte und verschachtelte Funde entfernen (z. B. Ubisoft http2 und http2\Default\Cache): sonst zählt die Größe doppelt
            var unique = items.GroupBy(i => i.Path.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            return unique.Where(i => !unique.Any(o => o != i && i.Path.StartsWith(o.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))).ToList();
        }

        // ─────────── Löschen ───────────

        private static (long Freed, int Failed) DeleteCleanupItems(List<TidyItem> items, List<string> protectedDirs)
        {
            long freed = 0;
            int failed = 0;
            var guards = protectedDirs.Select(d => d.TrimEnd('\\') + "\\").ToList();

            foreach (var item in items)
            {
                string path;
                try { path = System.IO.Path.GetFullPath(item.Path).TrimEnd('\\'); }
                catch { failed++; continue; }

                // Sicherheitsnetz: nie ein Laufwerk und nie einen Ordner, in dem ein installiertes Spiel liegt
                if (path.Length < 8 || System.IO.Path.GetPathRoot(path)?.TrimEnd('\\') == path
                    || guards.Any(g => g.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase)))
                {
                    failed++;
                    continue;
                }
                if (!Directory.Exists(path)) continue;

                try
                {
                    if (item.Recycle)
                    {
                        // Zu groß für den Papierkorb löscht Windows ohne Rückfrage endgültig: Spielstand-Ordner dann lieber nicht
                        if (item.Bytes > 2L * 1024 * 1024 * 1024) { failed++; continue; }
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    }
                    else
                    {
                        try { Directory.Delete(path, true); }
                        catch (UnauthorizedAccessException)
                        {
                            // Schreibgeschützte Dateien (häufig bei Installern) freigeben und nochmal
                            foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                            {
                                try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                            }
                            Directory.Delete(path, true);
                        }
                    }
                }
                catch { }

                if (Directory.Exists(path))
                {
                    long left = GetDirectorySize(path);
                    freed += Math.Max(0, item.Bytes - left);
                    failed++;
                }
                else
                {
                    freed += item.Bytes;
                }
            }
            return (freed, failed);
        }
    }
}
