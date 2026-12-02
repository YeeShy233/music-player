using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

// 最简骨架：开窗、选文件夹、列表、双击播放、播放暂停、进度
static class Program
{
    [STAThread]
    static void Main()
    {
        var app = new Application();
        app.Run(new MainWindow());
    }
}

public class MainWindow : Window
{
    static SolidColorBrush B(uint a)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(a >> 24), (byte)(a >> 16), (byte)(a >> 8), (byte)a));
        b.Freeze();
        return b;
    }

    readonly MediaPlayer player = new MediaPlayer();
    readonly DispatcherTimer timer = new DispatcherTimer();
    readonly List<string> files = new List<string>();
    ListBox listBox;
    TextBlock pathText, timeText;
    Slider seek;
    Button playButton;
    bool seeking = false;

    public MainWindow()
    {
        Title = "鲸鱼播放器 (骨架)";
        Width = 820; Height = 520;
        Background = B(0xFF161616);
        Foreground = B(0xFFD4D4D4);
        FontFamily = new FontFamily("Microsoft YaHei UI");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        AllowDrop = true;

        var root = new DockPanel();
        Content = root;

        // 顶栏
        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10), Background = B(0xFF1E1E1E) };
        var openBtn = new Button { Content = "打开文件夹", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 10, 0), Background = B(0xFF2A2A2A), Foreground = B(0xFFD4D4D4), BorderBrush = B(0xFF3A3A3A) };
        openBtn.Click += (s, e) => Browse();
        pathText = new TextBlock { Text = "还没选文件夹", Foreground = B(0xFF8A8A8A), VerticalAlignment = VerticalAlignment.Center };
        top.Children.Add(openBtn);
        top.Children.Add(pathText);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        // 底部
        var bottom = new StackPanel { Margin = new Thickness(10), Background = B(0xFF1E1E1E) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        var seekRow = new DockPanel();
        seek = new Slider { Minimum = 0, Maximum = 1, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        seek.PreviewMouseLeftButtonDown += (s, e) => seeking = true;
        seek.PreviewMouseLeftButtonUp += (s, e) =>
        {
            seeking = false;
            if (player.NaturalDuration.HasTimeSpan) player.Position = TimeSpan.FromSeconds(seek.Value);
        };
        timeText = new TextBlock { Text = "00:00 / 00:00", Foreground = B(0xFF8A8A8A), MinWidth = 110, TextAlignment = TextAlignment.Right, FontFamily = new FontFamily("Consolas"), Margin = new Thickness(8, 0, 0, 0) };
        seekRow.Children.Add(timeText);
        DockPanel.SetDock(timeText, Dock.Right);
        seekRow.Children.Add(seek);
        bottom.Children.Add(seekRow);

        var ctrl = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        playButton = new Button { Content = "▶", Width = 46, Padding = new Thickness(0, 4, 0, 4), Background = B(0xFF2A2A2A), Foreground = B(0xFFD4D4D4), BorderBrush = B(0xFF3A3A3A) };
        playButton.Click += (s, e) => Toggle();
        var prev = new Button { Content = "⏮", Width = 40, Margin = new Thickness(0, 0, 6, 0), Background = B(0xFF2A2A2A), Foreground = B(0xFFD4D4D4), BorderBrush = B(0xFF3A3A3A) };
        prev.Click += (s, e) => Step(-1);
        var next = new Button { Content = "⏭", Width = 40, Margin = new Thickness(6, 0, 0, 0), Background = B(0xFF2A2A2A), Foreground = B(0xFFD4D4D4), BorderBrush = B(0xFF3A3A3A) };
        next.Click += (s, e) => Step(1);
        ctrl.Children.Add(prev);
        ctrl.Children.Add(playButton);
        ctrl.Children.Add(next);
        bottom.Children.Add(ctrl);
        root.Children.Add(bottom);

        // 列表
        listBox = new ListBox
        {
            Background = B(0xFF161616),
            Foreground = B(0xFFD4D4D4),
            BorderThickness = new Thickness(0),
            Margin = new Thickness(10, 0, 10, 0)
        };
        listBox.MouseDoubleClick += (s, e) => PlaySelected();
        root.Children.Add(listBox);

        player.MediaEnded += (s, e) => Dispatcher.BeginInvoke(new Action(() => Step(1)));
        player.Volume = 0.8;
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.Tick += OnTick;
        timer.Start();

        Drop += OnDrop;
        DragOver += (s, e) => { e.Effects = DragDropEffects.Copy; e.Handled = true; };
        PreviewKeyDown += (s, e) => { if (e.Key == Key.Space) { Toggle(); e.Handled = true; } };
    }

    void Browse()
    {
        var dlg = new System.Windows.Forms.FolderBrowserDialog();
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) Load(dlg.SelectedPath);
    }

    void Load(string dir)
    {
        files.Clear();
        var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".wma", ".ogg", ".opus" };
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                if (exts.Contains(Path.GetExtension(f))) files.Add(f);
        }
        catch { }
        files.Sort(StringComparer.CurrentCultureIgnoreCase);
        listBox.Items.Clear();
        foreach (var f in files) listBox.Items.Add(Path.GetFileNameWithoutExtension(f));
        pathText.Text = dir + "   (" + files.Count + " 首)";
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var items = (string[])e.Data.GetData(DataFormats.FileDrop);
        if (items.Length > 0 && Directory.Exists(items[0])) Load(items[0]);
    }

    void PlaySelected()
    {
        int i = listBox.SelectedIndex;
        if (i < 0 || i >= files.Count) return;
        Play(i);
    }

    void Play(int i)
    {
        try
        {
            player.Open(new Uri(files[i]));
            player.Play();
            listBox.SelectedIndex = i;
            playButton.Content = "⏸";
        }
        catch { }
    }

    void Step(int d)
    {
        int i = listBox.SelectedIndex;
        if (files.Count == 0) return;
        i = (i < 0) ? 0 : ((i + d) % files.Count + files.Count) % files.Count;
        Play(i);
    }

    void Toggle()
    {
        if (listBox.SelectedIndex < 0) { if (files.Count > 0) Play(0); return; }
        if (playButton.Content as string == "⏸") { player.Pause(); playButton.Content = "▶"; }
        else { player.Play(); playButton.Content = "⏸"; }
    }

    void OnTick(object s, EventArgs e)
    {
        if (seeking) return;
        if (player.NaturalDuration.HasTimeSpan)
        {
            seek.Maximum = Math.Max(1, player.NaturalDuration.TimeSpan.TotalSeconds);
            seek.Value = player.Position.TotalSeconds;
            timeText.Text = player.Position.ToString("mm\\:ss") + " / " + player.NaturalDuration.TimeSpan.ToString("mm\\:ss");
        }
    }
}
