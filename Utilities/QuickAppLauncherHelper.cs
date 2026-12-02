using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using CatchCapture.Models;
using Microsoft.Win32;
using WpfImage = System.Windows.Controls.Image;

namespace CatchCapture.Utilities
{
    /// <summary>
    /// SimpleModeWindow와 TrayModeWindow에서 공용으로 사용하는 외부 앱 바로가기 탐색 및 실행 헬퍼
    /// </summary>
    internal static class QuickAppLauncherHelper
    {
        public static void LaunchShortcut(ExternalAppShortcut app, Func<string, string> formatErrorMessage)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = string.IsNullOrWhiteSpace(app.TargetPath) ? app.DisplayName : app.TargetPath,
                    WorkingDirectory = string.IsNullOrWhiteSpace(app.WorkingDirectory) ? null : app.WorkingDirectory,
                    Arguments = string.IsNullOrWhiteSpace(app.Arguments) ? null : app.Arguments,
                    UseShellExecute = true
                };
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(formatErrorMessage(ex.Message));
            }
        }

        public static async Task<ExternalAppShortcut?> OpenAppPickerAsync(
            Window owner,
            Func<string, WpfImage?> createImageFromPath,
            string title,
            string sortAscText,
            string sortDescText,
            string browseText,
            string confirmText,
            string cancelText,
            string selectExecutableTitle)
        {
            return await Task.Run(() =>
            {
                try
                {
                    var entries = EnumerateInstalledApplications();
                    ExternalAppShortcut? result = null;

                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        var win = new Window
                        {
                            Title = title,
                            Width = 420,
                            Height = 560,
                            WindowStartupLocation = WindowStartupLocation.CenterOwner,
                            Owner = owner,
                            ResizeMode = ResizeMode.CanResizeWithGrip
                        };
                        var grid = new Grid();
                        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        grid.RowDefinitions.Add(new RowDefinition());
                        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                        var header = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Margin = new Thickness(8, 8, 8, 0),
                            HorizontalAlignment = HorizontalAlignment.Right
                        };
                        var sortBtn = new Button
                        {
                            Content = sortAscText,
                            Padding = new Thickness(10, 2, 10, 2),
                            Height = 26,
                            MinWidth = 96
                        };
                        header.Children.Add(sortBtn);
                        Grid.SetRow(header, 0);
                        grid.Children.Add(header);

                        var list = new ListBox { Margin = new Thickness(8) };
                        Grid.SetRow(list, 1);
                        grid.Children.Add(list);

                        bool asc = true;
                        void RefreshList()
                        {
                            list.Items.Clear();
                            var seq = asc
                                ? entries.OrderBy(t => t.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                                : entries.OrderByDescending(t => t.DisplayName, StringComparer.CurrentCultureIgnoreCase);

                            foreach (var entry in seq)
                            {
                                var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4) };
                                var img = createImageFromPath(entry.IconPath);
                                if (img != null) sp.Children.Add(img);
                                sp.Children.Add(new TextBlock
                                {
                                    Text = entry.DisplayName,
                                    Margin = new Thickness(8, 0, 0, 0),
                                    VerticalAlignment = VerticalAlignment.Center
                                });
                                list.Items.Add(new ListBoxItem { Content = sp, Tag = entry });
                            }

                            sortBtn.Content = asc ? sortAscText : sortDescText;
                        }

                        sortBtn.Click += (ss, ee) => { asc = !asc; RefreshList(); };
                        RefreshList();

                        var bottom = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            Margin = new Thickness(8)
                        };
                        var browse = new Button { Content = browseText, Margin = new Thickness(0, 0, 8, 0) };
                        var ok = new Button { Content = confirmText, IsDefault = true };
                        var cancel = new Button { Content = cancelText, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
                        bottom.Children.Add(browse);
                        bottom.Children.Add(ok);
                        bottom.Children.Add(cancel);
                        Grid.SetRow(bottom, 2);
                        grid.Children.Add(bottom);
                        win.Content = grid;

                        browse.Click += (s, e) =>
                        {
                            var ofd = new OpenFileDialog
                            {
                                Title = selectExecutableTitle,
                                Filter = "Programs|*.exe;*.lnk|All|*.*"
                            };
                            if (ofd.ShowDialog(win) == true)
                            {
                                var name = Path.GetFileNameWithoutExtension(ofd.FileName);
                                result = new ExternalAppShortcut { DisplayName = name, TargetPath = ofd.FileName };
                                win.DialogResult = true;
                                win.Close();
                            }
                        };

                        ok.Click += (s, e) =>
                        {
                            if (list.SelectedItem is ListBoxItem lbi &&
                                lbi.Tag is ValueTuple<string, string, string> selected)
                            {
                                result = new ExternalAppShortcut
                                {
                                    DisplayName = selected.Item1,
                                    TargetPath = selected.Item2,
                                    IconPath = selected.Item3
                                };
                                win.DialogResult = true;
                                win.Close();
                            }
                        };

                        win.ShowDialog();
                    });

                    return result;
                }
                catch
                {
                    return null;
                }
            });
        }

        public static List<(string DisplayName, string TargetPath, string IconPath)> EnumerateInstalledApplications()
        {
            var result = new List<(string DisplayName, string TargetPath, string IconPath)>();
            try
            {
                var roots = new (RegistryKey root, string path)[]
                {
                    (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                    (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                    (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
                    (Registry.CurrentUser, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
                };

                foreach (var (root, path) in roots)
                {
                    using var key = root.OpenSubKey(path);
                    if (key == null) continue;

                    foreach (var sub in key.GetSubKeyNames())
                    {
                        using var appKey = key.OpenSubKey(sub);
                        if (appKey == null) continue;

                        string? name = appKey.GetValue("DisplayName") as string;
                        if (string.IsNullOrWhiteSpace(name)) continue;

                        if (appKey.GetValue("SystemComponent") is int sc && sc == 1) continue;

                        string? displayIcon = appKey.GetValue("DisplayIcon") as string;
                        string? installLocation = appKey.GetValue("InstallLocation") as string;
                        string? uninstallString = appKey.GetValue("UninstallString") as string;

                        string exePath = string.Empty;
                        string iconPath = string.Empty;

                        if (!string.IsNullOrWhiteSpace(displayIcon))
                        {
                            iconPath = CleanIconPath(displayIcon);
                            if (File.Exists(iconPath) &&
                                Path.GetExtension(iconPath).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                            {
                                exePath = iconPath;
                            }
                        }

                        if (string.IsNullOrEmpty(exePath) &&
                            !string.IsNullOrWhiteSpace(installLocation) &&
                            Directory.Exists(installLocation))
                        {
                            try
                            {
                                var exes = Directory.EnumerateFiles(installLocation, "*.exe", SearchOption.TopDirectoryOnly)
                                                    .Select(p => new FileInfo(p))
                                                    .OrderByDescending(fi => fi.Length)
                                                    .ToList();
                                if (exes.Count > 0)
                                {
                                    exePath = exes[0].FullName;
                                    if (string.IsNullOrEmpty(iconPath)) iconPath = exePath;
                                }
                            }
                            catch { }
                        }

                        if (string.IsNullOrEmpty(exePath) && !string.IsNullOrWhiteSpace(uninstallString))
                        {
                            string candidate = ExtractQuotedPath(uninstallString);
                            if (string.IsNullOrEmpty(candidate))
                            {
                                candidate = uninstallString.Split(' ').FirstOrDefault() ?? string.Empty;
                            }

                            if (File.Exists(candidate))
                            {
                                exePath = candidate;
                                if (string.IsNullOrEmpty(iconPath)) iconPath = exePath;
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(exePath) || !string.IsNullOrWhiteSpace(iconPath))
                        {
                            var pathForLaunch = !string.IsNullOrWhiteSpace(exePath) ? exePath : iconPath;
                            var pathForIcon = !string.IsNullOrWhiteSpace(iconPath) ? iconPath : exePath;
                            result.Add((name, pathForLaunch, pathForIcon));
                        }
                    }
                }
            }
            catch { }

            return result
                .GroupBy(t => (t.DisplayName, t.TargetPath))
                .Select(g => g.First())
                .OrderBy(t => t.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private static string CleanIconPath(string raw)
        {
            string s = raw.Trim().Trim('"');
            int comma = s.IndexOf(',');
            if (comma > 0) s = s.Substring(0, comma);
            return s;
        }

        private static string ExtractQuotedPath(string raw)
        {
            int first = raw.IndexOf('"');
            if (first >= 0)
            {
                int second = raw.IndexOf('"', first + 1);
                if (second > first) return raw.Substring(first + 1, second - first - 1);
            }
            return string.Empty;
        }
    }
}
