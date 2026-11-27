using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Shapes = System.Windows.Shapes;
using WBrush = System.Windows.Media.Brush;
using WColor = System.Windows.Media.Color;
using WPoint = System.Windows.Point;

namespace Game_launcher
{
    public partial class MainWindow
    {
        // ═════════════ Easter Egg „Jason & Lucia“ (in Strg + K eintippen) ═════════════
        // Das Launcher-Logo erscheint in einem Sonnenuntergang wie bei Vice City: schnelles
        // Zurückziehen, dann Stillstand. Im Launcher steckt nichts von Rockstar: Schrift und
        // Musik legt der Nutzer selbst in den Ordner %APPDATA%\Game_launcher\JasonLucia.

        private static string ViceEggDir => System.IO.Path.Combine(SettingsDir, "JasonLucia");
        private static readonly string[] ViceMusicExtensions = { ".mp3", ".wav", ".m4a", ".wma", ".aac" };
        private const double ViceMusicStartSeconds = 33;

        private EggRun? viceRun;
        private MediaPlayer? viceMusic;
        private System.Windows.Input.KeyEventHandler? viceKeys;

        /// <summary>Legt den Ordner an und sucht die eigene Musik und Schrift darin.</summary>
        private static (string? Music, System.Windows.Media.FontFamily? Font) ViceEggFiles()
        {
            string? music = null;
            System.Windows.Media.FontFamily? font = null;

            try
            {
                Directory.CreateDirectory(ViceEggDir);

                string readme = System.IO.Path.Combine(ViceEggDir, "LIESMICH.txt");
                if (!File.Exists(readme))
                {
                    File.WriteAllText(readme,
                        "Easter Egg \"Jason & Lucia\" (Strg + K, dann Jason & Lucia eintippen)\r\n\r\n" +
                        "Musik:   eine .mp3, .wav, .m4a, .wma oder .aac in diesen Ordner legen.\r\n" +
                        "         Sie läuft einmal, solange die Animation zu sehen ist.\r\n" +
                        "Schrift: eine .ttf oder .otf in diesen Ordner legen, dann wird das Logo damit geschrieben.\r\n" +
                        "         Ohne eigene Schrift nimmt der Launcher Bahnschrift (gehört zu Windows).\r\n\r\n" +
                        "Im Streamer-Modus bleibt die Musik aus.\r\n");
                }

                var files = Directory.GetFiles(ViceEggDir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                music = files.FirstOrDefault(f => ViceMusicExtensions.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant()));

                string? fontFile = files.FirstOrDefault(f => System.IO.Path.GetExtension(f).ToLowerInvariant() is ".ttf" or ".otf");
                if (fontFile != null)
                    font = Fonts.GetFontFamilies(new Uri(fontFile)).FirstOrDefault();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Jason & Lucia: " + ex.Message);
            }

            return (music, font);
        }

        private void PlayJasonLucia()
        {
            var (musicPath, customFont) = ViceEggFiles();

            if (!settings.PageAnimations || WindowRoot == null)
            {
                EggToast("🌴", "Jason & Lucia", "Willkommen in Vice City.", 6);
                UnlockSecret("secret_vice");
                return;
            }

            FinishViceEgg(true);

            var run = BeginEggRun("vice");
            viceRun = run;
            var layer = run.Layer;
            layer.IsHitTestVisible = true;
            layer.Cursor = System.Windows.Input.Cursors.Hand;
            System.Windows.Controls.Panel.SetZIndex(layer, 150);

            double width = Math.Max(600, WindowRoot.ActualWidth);
            double height = Math.Max(400, WindowRoot.ActualHeight);
            double horizon = height * 0.7;
            var ink = new SolidColorBrush(WColor.FromRgb(0x14, 0x0A, 0x24));

            // ── Himmel ──
            var sky = new Shapes.Rectangle
            {
                Width = width,
                Height = horizon + 2,
                Fill = new LinearGradientBrush(new GradientStopCollection
                {
                    new(WColor.FromRgb(0x10, 0x0B, 0x2E), 0.0),
                    new(WColor.FromRgb(0x36, 0x1C, 0x6B), 0.38),
                    new(WColor.FromRgb(0xA8, 0x36, 0x7C), 0.68),
                    new(WColor.FromRgb(0xFF, 0x76, 0x6A), 0.88),
                    new(WColor.FromRgb(0xFF, 0xB8, 0x6E), 1.0)
                }, 90)
            };
            layer.Children.Add(sky);

            // ── Sterne oben ──
            for (int i = 0; i < 46; i++)
            {
                double size = 1.5 + random.NextDouble() * 2;
                var star = new Shapes.Ellipse { Width = size, Height = size, Fill = System.Windows.Media.Brushes.White, Opacity = 0 };
                Canvas.SetLeft(star, random.NextDouble() * width);
                Canvas.SetTop(star, random.NextDouble() * horizon * 0.45);
                layer.Children.Add(star);
                star.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.15, 0.85, TimeSpan.FromMilliseconds(900 + random.Next(1600)))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    BeginTime = TimeSpan.FromMilliseconds(random.Next(1200))
                });
            }

            // ── Sonne mit Streifen, geht hinter dem Meer auf ──
            double sunSize = Math.Min(width, height) * 0.46;
            var sun = new Shapes.Ellipse
            {
                Width = sunSize,
                Height = sunSize,
                Fill = new LinearGradientBrush(WColor.FromRgb(0xFF, 0xE3, 0x8A), WColor.FromRgb(0xFF, 0x4E, 0x8E), 90),
                OpacityMask = ViceStripes(),
                Effect = settings.PerformanceMode ? null : new DropShadowEffect { Color = WColor.FromRgb(0xFF, 0x6A, 0x8A), BlurRadius = 70, ShadowDepth = 0, Opacity = 0.85 }
            };
            var sunMove = new TranslateTransform(0, sunSize * 0.75);
            sun.RenderTransform = sunMove;
            Canvas.SetLeft(sun, (width - sunSize) / 2);
            Canvas.SetTop(sun, horizon - sunSize * 0.78);
            layer.Children.Add(sun);

            // ── Meer ──
            var sea = new Shapes.Rectangle
            {
                Width = width,
                Height = height - horizon,
                Fill = new LinearGradientBrush(WColor.FromRgb(0x3E, 0x1F, 0x5E), WColor.FromRgb(0x0E, 0x08, 0x20), 90)
            };
            Canvas.SetTop(sea, horizon);
            layer.Children.Add(sea);

            var horizonLine = new Shapes.Rectangle
            {
                Width = width,
                Height = 2,
                Fill = new LinearGradientBrush(new GradientStopCollection
                {
                    new(WColor.FromArgb(0, 0xFF, 0xC2, 0x8A), 0), new(WColor.FromRgb(0xFF, 0xC2, 0x8A), 0.5), new(WColor.FromArgb(0, 0xFF, 0xC2, 0x8A), 1)
                }, 0),
                Opacity = 0
            };
            Canvas.SetTop(horizonLine, horizon - 1);
            layer.Children.Add(horizonLine);

            // Spiegelung der Sonne im Wasser
            for (int i = 0; i < 7; i++)
            {
                double w = sunSize * (0.75 - i * 0.08);
                var glint = new Shapes.Rectangle
                {
                    Width = w,
                    Height = 3 + i * 0.6,
                    RadiusX = 2,
                    RadiusY = 2,
                    Fill = new SolidColorBrush(WColor.FromRgb(0xFF, 0x8F, 0xB0)),
                    Opacity = 0
                };
                Canvas.SetLeft(glint, (width - w) / 2 + (i % 2 == 0 ? -10 : 10));
                Canvas.SetTop(glint, horizon + 10 + i * (height - horizon) / 9);
                layer.Children.Add(glint);
                glint.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.12, 0.6, TimeSpan.FromMilliseconds(700 + i * 130))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    BeginTime = TimeSpan.FromMilliseconds(1200 + i * 90)
                });
            }

            // ── Palmen links und rechts ──
            double palmHeight = height * 0.62;
            var palmLeft = VicePalm(palmHeight, false, ink);
            var palmRight = VicePalm(palmHeight * 0.85, true, ink);
            Canvas.SetLeft(palmLeft, -palmHeight * 0.12);
            Canvas.SetTop(palmLeft, height - palmHeight + 6);
            Canvas.SetLeft(palmRight, width - palmHeight * 0.85 * 0.78);
            Canvas.SetTop(palmRight, height - palmHeight * 0.85 + 6);
            layer.Children.Add(palmLeft);
            layer.Children.Add(palmRight);

            // ── Abdunkelung am Rand ──
            layer.Children.Add(new Shapes.Rectangle
            {
                Width = width,
                Height = height,
                IsHitTestVisible = false,
                Fill = new RadialGradientBrush(new GradientStopCollection
                {
                    // Durchsichtig in derselben Farbe, sonst entsteht ein milchiger Ring (Colors.Transparent ist durchsichtiges Weiß)
                    new(WColor.FromArgb(0x00, 0x05, 0x02, 0x10), 0.6), new(WColor.FromArgb(0x90, 0x05, 0x02, 0x10), 1.0)
                })
                {
                    RadiusX = 0.75,
                    RadiusY = 0.75
                }
            });

            // ── Logo ──
            var mark = BuildViceWordmark(customFont ?? new System.Windows.Media.FontFamily("Bahnschrift"), Math.Min(width * 0.24, height * 0.36));
            mark.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            if (mark.DesiredSize.Width > width * 0.88)
            {
                double fit = width * 0.88 / mark.DesiredSize.Width;
                mark.LayoutTransform = new ScaleTransform(fit, fit);
                mark.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            }
            var markSize = mark.DesiredSize;
            Canvas.SetLeft(mark, (width - markSize.Width) / 2);
            Canvas.SetTop(mark, height * 0.4 - markSize.Height / 2);
            mark.Opacity = 0;
            var markScale = new ScaleTransform(2.8, 2.8);
            var markShake = new TranslateTransform();
            mark.RenderTransformOrigin = new WPoint(0.5, 0.5);
            mark.RenderTransform = new TransformGroup { Children = { markScale, markShake } };
            var markBlur = new BlurEffect { Radius = 28 };
            if (!settings.PerformanceMode) mark.Effect = markBlur;
            layer.Children.Add(mark);

            var flash = new Shapes.Rectangle { Width = width, Height = height, Fill = System.Windows.Media.Brushes.White, Opacity = 0, IsHitTestVisible = false };
            layer.Children.Add(flash);

            // ── Ablauf ──
            static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);
            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };

            layer.Opacity = 0;
            layer.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Ms(600)));
            sunMove.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(sunSize * 0.75, 0, Ms(5200)) { BeginTime = Ms(300), EasingFunction = easeOut });
            horizonLine.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 0.9, Ms(900)) { BeginTime = Ms(1450) });

            foreach (var (palm, from) in new[] { (palmLeft, -palmHeight * 0.5), (palmRight, palmHeight * 0.5) })
            {
                var slide = new TranslateTransform(from, 0);
                palm.RenderTransform = slide;
                slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, 0, Ms(1400)) { BeginTime = Ms(200), EasingFunction = easeOut });
            }

            // Schnell aus der Nähe nach hinten ziehen und hart stehen bleiben
            const double land = 1450;
            var pull = new PowerEase { Power = 5, EasingMode = EasingMode.EaseOut };
            mark.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Ms(260)) { BeginTime = Ms(land - 560) });
            markScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(2.8, 1, Ms(560)) { BeginTime = Ms(land - 560), EasingFunction = pull });
            markScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(2.8, 1, Ms(560)) { BeginTime = Ms(land - 560), EasingFunction = pull });
            markBlur.BeginAnimation(BlurEffect.RadiusProperty, new DoubleAnimation(28, 0, Ms(480)) { BeginTime = Ms(land - 560) });

            var shake = new DoubleAnimationUsingKeyFrames { BeginTime = Ms(land) };
            foreach (var (t, x) in new[] { (0.0, 0.0), (50.0, -9.0), (100.0, 7.0), (150.0, -4.0), (200.0, 2.0), (260.0, 0.0) })
                shake.KeyFrames.Add(new LinearDoubleKeyFrame(x, KeyTime.FromTimeSpan(Ms(t))));
            markShake.BeginAnimation(TranslateTransform.YProperty, shake);
            flash.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimationUsingKeyFrames
            {
                BeginTime = Ms(land),
                KeyFrames =
                {
                    new LinearDoubleKeyFrame(0.5, KeyTime.FromTimeSpan(Ms(0))),
                    new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(Ms(650)), easeOut)
                }
            });

            // Danach ganz langsam heranfahren (kein Stillstand wie ein Standbild)
            int total = musicPath != null && !StreamerOn ? 15000 : 8500;
            var drift = new DoubleAnimation(1, 1.06, Ms(total - land)) { BeginTime = Ms(land + 300) };
            var tick = new DispatcherTimer { Interval = Ms(land + 260) };
            tick.Tick += (_, _) =>
            {
                tick.Stop();
                mark.Effect = null;   // Unschärfe ist durch, spart Rechenzeit
                markScale.BeginAnimation(ScaleTransform.ScaleXProperty, drift);
                markScale.BeginAnimation(ScaleTransform.ScaleYProperty, drift);
            };
            tick.Start();
            run.Hop = tick;

            // ── Musik (nur eigene Datei, nicht im Streamer-Modus) ──
            if (musicPath != null && !StreamerOn)
            {
                try
                {
                    var player = new MediaPlayer { Volume = 0.7 };
                    viceMusic = player;

                    // Die Musik startet bei Sekunde 33 (bei kürzeren Dateien von vorn).
                    // Die Position lässt sich erst setzen, wenn die Datei geöffnet ist.
                    player.MediaOpened += (_, _) =>
                    {
                        if (viceMusic != player) return;   // Szene schon vorbei
                        var start = TimeSpan.FromSeconds(ViceMusicStartSeconds);
                        if (!player.NaturalDuration.HasTimeSpan || player.NaturalDuration.TimeSpan > start + TimeSpan.FromSeconds(5))
                            player.Position = start;
                        player.Play();
                    };
                    player.Open(new Uri(musicPath));
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("Jason & Lucia Musik: " + ex.Message);
                    viceMusic = null;
                }
            }

            // ── Überspringen: Klick oder beliebige Taste ──
            layer.MouseLeftButtonUp += (_, _) => FinishViceEgg(false);
            viceKeys = (_, e) =>
            {
                e.Handled = true;
                FinishViceEgg(false);
            };
            PreviewKeyDown += viceKeys;

            bool hintMusic = musicPath == null;
            run.End = new DispatcherTimer { Interval = Ms(total) };
            run.End.Tick += (_, _) => FinishViceEgg(false);
            run.End.Start();

            run.Layer.Tag = hintMusic;
        }

        /// <summary>Beendet die Szene. Bei „immediately“ ohne Ausblenden, Erfolg und Hinweise.</summary>
        private void FinishViceEgg(bool immediately)
        {
            var run = viceRun;
            if (run == null) return;
            viceRun = null;

            if (viceKeys != null)
            {
                PreviewKeyDown -= viceKeys;
                viceKeys = null;
            }

            FadeOutViceMusic(immediately);
            EndEggRun(run, immediately);
            if (immediately) return;

            UnlockSecret("secret_vice");
            if (run.Layer.Tag is true && !StreamerOn)
                ShowToast("🎵", Loc.T("Jason & Lucia"),
                    Loc.T("Leg eine eigene MP3 (und wenn du willst eine Schrift) in den Ordner JasonLucia, dann läuft beim nächsten Mal Musik dazu. Klick hier zum Öffnen."),
                    10, () => OpenShell(ViceEggDir), true);
        }

        private void FadeOutViceMusic(bool immediately)
        {
            var player = viceMusic;
            if (player == null) return;
            viceMusic = null;

            if (immediately)
            {
                player.Stop();
                player.Close();
                return;
            }

            double start = player.Volume;
            int step = 0;
            var fade = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            fade.Tick += (_, _) =>
            {
                step++;
                player.Volume = Math.Max(0, start * (1 - step / 24.0));
                if (step < 24) return;
                fade.Stop();
                player.Stop();
                player.Close();
            };
            fade.Start();
        }

        /// <summary>Logo im Stil eines Sonnenuntergangs: Pudel, groß „DFP“ mit Verlauf und weißer Kante, daneben gestapelt „PRO / LAUNCHER“.</summary>
        private FrameworkElement BuildViceWordmark(System.Windows.Media.FontFamily font, double bigSize)
        {
            double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var typeface = new Typeface(font, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

            var big = new FormattedText("DFP", CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                typeface, bigSize, System.Windows.Media.Brushes.White, pixelsPerDip).BuildGeometry(new WPoint(0, 0));
            var bounds = big.Bounds;
            big.Transform = new TranslateTransform(-bounds.X + 6, -bounds.Y + 6);

            var fill = new LinearGradientBrush(new GradientStopCollection
            {
                new(WColor.FromRgb(0xFF, 0xF0, 0xB0), 0.0),
                new(WColor.FromRgb(0xFF, 0xA2, 0x6C), 0.32),
                new(WColor.FromRgb(0xFF, 0x4F, 0x9A), 0.62),
                new(WColor.FromRgb(0x7B, 0x3C, 0xFF), 1.0)
            }, 90);

            var bigPath = new Shapes.Path
            {
                Data = big,
                Fill = fill,
                Stroke = System.Windows.Media.Brushes.White,
                StrokeThickness = Math.Max(2, bigSize * 0.018),
                StrokeLineJoin = PenLineJoin.Round,
                Width = bounds.Width + 12,
                Height = bounds.Height + 12,
                Effect = settings.PerformanceMode ? null : new DropShadowEffect { Color = WColor.FromRgb(0xFF, 0x4F, 0x9A), BlurRadius = 48, ShadowDepth = 0, Opacity = 0.9 }
            };

            // Gelesen von links nach rechts: Pudel · DFP · PRO / LAUNCHER
            // (die kleinen weißen Zeilen stehen gestapelt und oben bündig wie „Grand Theft Auto“ beim Original)
            double small = bigSize * 0.2;
            TextBlock Line(string text) => new()
            {
                Text = text,
                FontFamily = font,
                FontWeight = FontWeights.Bold,
                FontSize = small,
                LineHeight = small * 0.95,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Foreground = System.Windows.Media.Brushes.White
            };

            var words = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(bigSize * 0.08, bigSize * 0.02, 0, 0),
                Effect = settings.PerformanceMode ? null : new DropShadowEffect { Color = WColor.FromRgb(0x2A, 0x0E, 0x4A), BlurRadius = 18, ShadowDepth = 0, Opacity = 0.9 }
            };
            words.Children.Add(Line("PRO"));
            words.Children.Add(Line("LAUNCHER"));

            var poodle = BuildVicePoodle(bounds.Height + 12, fill);
            poodle.VerticalAlignment = VerticalAlignment.Bottom;
            poodle.Margin = new Thickness(0, 0, bigSize * 0.08, 0);

            var mark = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            mark.Children.Add(poodle);
            mark.Children.Add(bigPath);
            mark.Children.Add(words);
            return mark;
        }

        /// <summary>Der Pudel aus dem Launcher-Logo als Silhouette im selben Stil wie die Buchstaben: Verlauf, weiße Kante, Leuchten.</summary>
        private FrameworkElement BuildVicePoodle(double height, WBrush fill)
        {
            static Geometry U(Geometry a, Geometry b) => Geometry.Combine(a, b, GeometryCombineMode.Union, null);
            static EllipseGeometry E(double x, double y, double w, double h) => new(new System.Windows.Rect(x, y, w, h));

            // Formen aus DfpLogo (MainWindow.xaml), Koordinaten 0..500
            Geometry shape = Geometry.Parse("M 140 460 C 140 380, 200 350, 250 350 C 300 350, 360 380, 360 460 Z");
            shape = U(shape, Geometry.Parse("M 130 180 C 100 200, 110 320, 160 310 C 190 300, 180 220, 160 180 Z"));
            shape = U(shape, Geometry.Parse("M 370 180 C 400 200, 390 320, 340 310 C 310 300, 320 220, 340 180 Z"));
            shape = U(shape, E(165, 115, 170, 170));
            shape = U(shape, E(185, 70, 130, 90));
            shape = U(shape, E(180, 95, 80, 60));
            shape = U(shape, E(240, 95, 80, 60));
            shape = U(shape, new RectangleGeometry(new System.Windows.Rect(198, 262, 104, 100), 30, 30));

            var ink = new SolidColorBrush(WColor.FromRgb(0x2A, 0x0E, 0x4A));
            var inner = new Canvas { Width = 500, Height = 500, RenderTransform = new TranslateTransform(-95, -62) };

            inner.Children.Add(new Shapes.Path
            {
                Data = shape,
                Fill = fill,
                Stroke = System.Windows.Media.Brushes.White,
                StrokeThickness = 9,
                StrokeLineJoin = PenLineJoin.Round
            });

            // Sonnenbrille: verspiegelte Gläser im Sonnenuntergang, weißes Gestell, Bügel bis zu den Ohren
            var lensFill = new LinearGradientBrush(new GradientStopCollection
            {
                new(WColor.FromRgb(0x1A, 0x0A, 0x33), 0.0),
                new(WColor.FromRgb(0x5A, 0x1F, 0x7A), 0.45),
                new(WColor.FromRgb(0xFF, 0x4F, 0x9A), 0.8),
                new(WColor.FromRgb(0xFF, 0xB0, 0x6E), 1.0)
            }, 90);
            foreach (string temple in new[] { "M 180 178 L 150 170", "M 320 178 L 350 170", "M 240 180 Q 250 171 260 180" })
            {
                inner.Children.Add(new Shapes.Path
                {
                    Data = Geometry.Parse(temple),
                    Stroke = System.Windows.Media.Brushes.White,
                    StrokeThickness = 7,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                });
            }
            foreach (string lens in new[]
            {
                "M 176 168 L 244 168 Q 246 198 228 210 L 194 210 Q 174 200 176 168 Z",
                "M 256 168 L 324 168 Q 326 200 306 210 L 272 210 Q 254 198 256 168 Z"
            })
            {
                inner.Children.Add(new Shapes.Path
                {
                    Data = Geometry.Parse(lens),
                    Fill = lensFill,
                    Stroke = System.Windows.Media.Brushes.White,
                    StrokeThickness = 6,
                    StrokeLineJoin = PenLineJoin.Round
                });
            }
            foreach (string glint in new[] { "M 188 196 L 206 176", "M 268 196 L 286 176" })
            {
                inner.Children.Add(new Shapes.Path
                {
                    Data = Geometry.Parse(glint),
                    Stroke = System.Windows.Media.Brushes.White,
                    StrokeThickness = 4,
                    Opacity = 0.75,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                });
            }

            inner.Children.Add(new Shapes.Path { Data = Geometry.Parse("M 235 220 Q 250 215 265 220 Q 268 235 250 242 Q 232 235 235 220 Z"), Fill = ink });
            inner.Children.Add(new Shapes.Path { Data = Geometry.Parse("M 240 248 Q 250 255 260 248"), Stroke = ink, StrokeThickness = 4 });

            // Halsband und Marke in Weiß
            inner.Children.Add(new Shapes.Path
            {
                Data = Geometry.Parse("M 165 340 Q 250 410 335 340"),
                Stroke = System.Windows.Media.Brushes.White,
                StrokeThickness = 14,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
            var tag = new Border
            {
                Width = 93,
                Height = 58,
                CornerRadius = new CornerRadius(10),
                Background = System.Windows.Media.Brushes.White,
                Child = new TextBlock
                {
                    Text = "DFP",
                    FontFamily = new System.Windows.Media.FontFamily("Arial Black"),
                    FontSize = 30,
                    Foreground = ink,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Canvas.SetLeft(tag, 203.5);
            Canvas.SetTop(tag, 358.5);
            inner.Children.Add(tag);

            // Sichtbarer Bereich der Figur: x 95..405, y 62..466
            var figure = new Canvas { Width = 310, Height = 404 };
            figure.Children.Add(inner);

            return BuildViceCard(height, new Viewbox { Stretch = Stretch.Uniform, Child = figure });
        }

        /// <summary>
        /// Rahmen um den Pudel wie ein Motiv aus einem Ladebildschirm: weiße Kante, innen ein kleiner
        /// Sonnenuntergang mit Sonne, Meer und Palmen, oben fünf Fahndungssterne.
        /// </summary>
        private FrameworkElement BuildViceCard(double height, FrameworkElement figure)
        {
            double width = height * 0.82;
            double edge = Math.Max(3, height * 0.028);
            double corner = height * 0.07;
            double innerW = width - edge * 2, innerH = height - edge * 2;

            var scene = new Grid
            {
                Width = innerW,
                Height = innerH,
                ClipToBounds = true,
                Clip = new RectangleGeometry(new System.Windows.Rect(0, 0, innerW, innerH), corner * 0.7, corner * 0.7),
                Background = new LinearGradientBrush(new GradientStopCollection
                {
                    new(WColor.FromRgb(0x14, 0x0C, 0x38), 0.0),
                    new(WColor.FromRgb(0x4A, 0x1F, 0x7A), 0.4),
                    new(WColor.FromRgb(0xC2, 0x3C, 0x7E), 0.68),
                    new(WColor.FromRgb(0xFF, 0x8A, 0x66), 0.8)
                }, 90)
            };

            // Sonne und Meer
            double sunSize = innerW * 0.78;
            scene.Children.Add(new Shapes.Ellipse
            {
                Width = sunSize,
                Height = sunSize,
                Fill = new LinearGradientBrush(WColor.FromRgb(0xFF, 0xE3, 0x8A), WColor.FromRgb(0xFF, 0x4E, 0x8E), 90),
                OpacityMask = ViceStripes(),
                Opacity = 0.9,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, innerH * 0.8 - sunSize * 0.62, 0, 0)
            });
            scene.Children.Add(new Shapes.Rectangle
            {
                Height = innerH * 0.2,
                VerticalAlignment = VerticalAlignment.Bottom,
                Fill = new LinearGradientBrush(WColor.FromRgb(0x3E, 0x1F, 0x5E), WColor.FromRgb(0x12, 0x08, 0x26), 90)
            });

            // Zwei kleine Palmen am Rand
            var ink = new SolidColorBrush(WColor.FromRgb(0x14, 0x0A, 0x24));
            var palmL = VicePalm(innerH * 0.7, false, ink);
            palmL.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            palmL.VerticalAlignment = VerticalAlignment.Bottom;
            palmL.Margin = new Thickness(-innerH * 0.2, 0, 0, -4);
            var palmR = VicePalm(innerH * 0.58, true, ink);
            palmR.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            palmR.VerticalAlignment = VerticalAlignment.Bottom;
            palmR.Margin = new Thickness(0, 0, -innerH * 0.17, -4);
            scene.Children.Add(palmL);
            scene.Children.Add(palmR);

            // Der Pudel steht unten im Bild
            figure.Height = innerH * 0.8;
            figure.VerticalAlignment = VerticalAlignment.Bottom;
            figure.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            figure.Margin = new Thickness(0, 0, 0, -innerH * 0.02);
            scene.Children.Add(figure);

            // Fünf Fahndungssterne oben
            var stars = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, innerH * 0.045, 0, 0)
            };
            double starSize = innerW * 0.12;
            for (int i = 0; i < 5; i++)
            {
                stars.Children.Add(new Shapes.Path
                {
                    Data = ViceStar(starSize / 2),
                    Fill = System.Windows.Media.Brushes.White,
                    Stroke = ink,
                    StrokeThickness = Math.Max(1, starSize * 0.07),
                    StrokeLineJoin = PenLineJoin.Round,
                    Width = starSize,
                    Height = starSize,
                    Margin = new Thickness(starSize * 0.06, 0, starSize * 0.06, 0)
                });
            }
            scene.Children.Add(stars);

            return new Border
            {
                Width = width,
                Height = height,
                CornerRadius = new CornerRadius(corner),
                BorderBrush = System.Windows.Media.Brushes.White,
                BorderThickness = new Thickness(edge),
                Background = System.Windows.Media.Brushes.White,
                Child = scene,
                Effect = settings.PerformanceMode ? null : new DropShadowEffect { Color = WColor.FromRgb(0xFF, 0x4F, 0x9A), BlurRadius = 40, ShadowDepth = 0, Opacity = 0.85 }
            };
        }

        /// <summary>Fünfzackiger Stern mit Mittelpunkt (r, r).</summary>
        private static Geometry ViceStar(double r)
        {
            var figure = new PathFigure { IsClosed = true, IsFilled = true };
            for (int i = 0; i < 10; i++)
            {
                double radius = i % 2 == 0 ? r : r * 0.45;
                double angle = -Math.PI / 2 + i * Math.PI / 5;
                var p = new WPoint(r + Math.Cos(angle) * radius, r + Math.Sin(angle) * radius);
                if (i == 0) figure.StartPoint = p;
                else figure.Segments.Add(new LineSegment(p, true));
            }
            return new PathGeometry(new[] { figure });
        }

        /// <summary>Waagerechte Lücken in der unteren Hälfte der Sonne, nach unten breiter.</summary>
        private static LinearGradientBrush ViceStripes()
        {
            var stops = new GradientStopCollection { new(Colors.Black, 0) };
            double y = 0.5;
            double gap = 0.012;

            while (y < 1)
            {
                stops.Add(new GradientStop(Colors.Black, y));
                stops.Add(new GradientStop(Colors.Transparent, y));
                y += gap;
                if (y >= 1) break;
                stops.Add(new GradientStop(Colors.Transparent, y));
                stops.Add(new GradientStop(Colors.Black, y));
                y += Math.Max(0.025, 0.075 - gap);
                gap += 0.011;
            }

            stops.Add(new GradientStop(stops[^1].Color, 1));
            return new LinearGradientBrush(stops, new WPoint(0, 0), new WPoint(0, 1));
        }

        /// <summary>Palmen-Silhouette: gebogener Stamm und hängende Wedel, die leicht im Wind schwingen.</summary>
        private static Canvas VicePalm(double h, bool flip, WBrush ink)
        {
            static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

            double w = h * 0.8;
            var canvas = new Canvas { Width = w, Height = h, IsHitTestVisible = false };

            double baseX = w * 0.42;
            var crown = new WPoint(baseX + h * 0.17, h * 0.14);

            canvas.Children.Add(new Shapes.Path
            {
                Stroke = ink,
                StrokeThickness = h * 0.036,
                StrokeStartLineCap = PenLineCap.Flat,
                StrokeEndLineCap = PenLineCap.Round,
                Data = Geometry.Parse($"M {F(baseX)},{F(h + 4)} C {F(baseX)},{F(h * 0.62)} {F(baseX + h * 0.06)},{F(h * 0.32)} {F(crown.X)},{F(crown.Y)}")
            });

            var fronds = new Canvas { Width = w, Height = h };
            double length = h * 0.36;
            foreach (double degrees in new[] { -172.0, -146, -118, -88, -60, -32, -6, 158, 22 })
            {
                double a = degrees * Math.PI / 180;
                double dx = Math.Cos(a), dy = Math.Sin(a);
                double droop = length * (0.32 + 0.12 * Math.Abs(dx));
                var tip = new WPoint(crown.X + dx * length, crown.Y + dy * length * 0.6 + droop);
                var mid = new WPoint(crown.X + dx * length * 0.5, crown.Y + dy * length * 0.35 - length * 0.08);
                double nx = -(tip.Y - crown.Y), ny = tip.X - crown.X;
                double n = Math.Max(1, Math.Sqrt(nx * nx + ny * ny));
                nx /= n;
                ny /= n;
                double leaf = length * 0.13;

                fronds.Children.Add(new Shapes.Path
                {
                    Fill = ink,
                    Data = Geometry.Parse(
                        $"M {F(crown.X)},{F(crown.Y)} Q {F(mid.X + nx * leaf)},{F(mid.Y + ny * leaf)} {F(tip.X)},{F(tip.Y)} " +
                        $"Q {F(mid.X - nx * leaf * 0.35)},{F(mid.Y - ny * leaf * 0.35)} {F(crown.X)},{F(crown.Y)} Z")
                });
            }

            var sway = new RotateTransform(0, crown.X, crown.Y);
            fronds.RenderTransform = sway;
            sway.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(-2.5, 2.5, TimeSpan.FromMilliseconds(2600))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            });
            canvas.Children.Add(fronds);

            if (flip)
            {
                canvas.LayoutTransform = new ScaleTransform(-1, 1);
            }

            return canvas;
        }
    }
}
