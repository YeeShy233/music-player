# 鲸鱼播放器 WhalePlayer — 开发规格书

> 这份文档是给「写代码的 AI 或开发者」的需求说明。照着做就行，别自己发挥技术路线。
> 目标是一份能直接编译出可用成品的规格，篇幅约 250 行。

---

## 0. 一句话目标

Windows 上的**便携免安装本地音乐播放器**：一个 exe，双击就开，不写注册表、不写 AppData，整个文件夹拷到 U 盘还能用。界面学 foobar2000，列表优先、信息密度高、深色。

---

## 1. 硬约束

| 项 | 要求 |
|---|---|
| 平台 | Windows 10 1903+ / Windows 11（依赖 .NET Framework 4.8，系统自带） |
| 产物 | 单个 `WhalePlayer.exe`，100KB 量级；配置写在 exe 旁边的 `whale.cfg` |
| 安装 | 无需安装、无需管理员权限、不写注册表 |
| 编译 | 只用系统自带的 `csc.exe`，不装 SDK、不装 NuGet、不装 Node/Rust |
| 界面 | 深色、列表优先，不用第三方 UI 库 |

**明确不做**：Electron、Tauri、.NET 8 self-contained（体积 150MB+，违背便携要求）。

---

## 2. 已验证的环境事实（不要再试别的路径）

以下都是实测存在的，直接用：

- 编译器：`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`
- WPF 程序集目录：`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\`
  - 含 `PresentationFramework.dll`、`PresentationCore.dll`、`WindowsBase.dll`
- `System.Xaml.dll` 在框架**根目录**：`...\v4.0.30319\System.Xaml.dll`（不在 WPF 子目录里，这点容易踩）
- .NET Framework 版本：Release = 533509（即 4.8）
- 系统：Windows 10.0.26200

验证过的编译脚本（原样可用）：

```bat
@echo off
chcp 65001 >nul
set FW=C:\Windows\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" set FW=C:\Windows\Microsoft.NET\Framework\v4.0.30319
set CSC=%FW%\csc.exe
set WPF=%FW%\WPF
"%CSC%" /nologo /target:winexe /codepage:65001 /optimize+ ^
  /out:"%~dp0dist\WhalePlayer.exe" ^
  /r:"%WPF%\PresentationFramework.dll" /r:"%WPF%\PresentationCore.dll" ^
  /r:"%WPF%\WindowsBase.dll" /r:"%FW%\System.Xaml.dll" ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  "%~dp0src\WhalePlayer.cs"
if errorlevel 1 (echo BUILD FAILED & exit /b 1)
echo BUILD OK -^> dist\WhalePlayer.exe
```

**编译方式**：用纯 C# 代码搭界面，**不要用 XAML**。csc 不编译 XAML，走 XAML 就得引入 MSBuild，违背「零工具链」约束。

程序入口：

```csharp
[STAThread]
static void Main()
{
    var app = new System.Windows.Application();
    app.ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;
    app.Run(new MainWindow());
}
```

---

## 3. 功能需求

### P0 — 第一版必须有

1. **打开文件夹**：按钮弹目录选择框（用 `System.Windows.Forms.FolderBrowserDialog`），递归扫描子目录
2. **拖拽**：窗口接受拖入文件夹（递归扫）和单个音频文件
3. **列表**：`ListView` + `GridView` 四列 —— 标题 / 歌手 / 专辑 / 时长，支持选中高亮
4. **元数据**：读 ID3v2（mp3）、Vorbis Comment（flac），读不到就退回文件名
5. **搜索过滤**：顶部输入框，按标题/歌手/专辑实时过滤（不区分大小写）
6. **播放控制**：播放/暂停、上一首、下一首、进度条（可拖动跳转）、时间显示 `mm:ss / mm:ss`
7. **音量**：滑块 0–100，实时生效
8. **播放模式**：顺序 / 列表循环 / 单曲循环 / 随机，按钮循环切换
9. **双击播放**：列表双击某行开始播放
10. **快捷键**：空格播放暂停、←/→ 快退快进 5 秒、↑/↓ 音量 ±5、Enter 播放选中
11. **右键菜单**：在资源管理器里显示、从列表移除
12. **配置持久化**：退出保存音量、播放模式、已添加的文件夹；下次启动自动重新扫描这些文件夹

### P1 — 第二版

- 封面显示（ID3 APIC / FLAC PICTURE，播放条左侧 58×58）
- 歌词：读同目录同名 `.lrc`，滚动高亮；没有就留空
- 点击表头排序
- 记住上次播放位置

### P2 — 以后

收藏/自建歌单、频谱条、均衡器、倍速、睡眠定时、迷你窗口、托盘

---

## 4. 界面规格

```
┌────────────────────────────────────────────────────────────────────┐
│ [+ 打开文件夹]   库: D:\Music\流行 | D:\Music\古典        [搜索框]  │
├────────────────────────────────────────────────────────────────────┤
│ 标题                      歌手              专辑            时长    │
│ 晴天                      周杰伦            叶惠美          04:29  │
│ 富士山下                  陈奕迅            What's Going    04:19  │
│ …                                                                  │
├────────────────────────────────────────────────────────────────────┤
│ ▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬░░░░░░░░░░░░░░░░░░   02:13 / 04:29   │
│ [封面]  ⏮  ▶  ⏭  ↻ 列表循环    晴天 - 周杰伦 · 叶惠美    🔊 ▬▬▬▬  │
└────────────────────────────────────────────────────────────────────┘
```

- 窗口：1060 × 680，最小 760 × 460，居中启动
- 字体：`Microsoft YaHei UI`；时间用 `Consolas`
- 列宽：标题 380 / 歌手 220 / 专辑 220 / 时长 70

配色（全部十六进制，直接照抄）：

| 用途 | 色值 |
|---|---|
| 窗口背景 | `#161616` |
| 面板/顶栏/播放条 | `#1E1E1E` |
| 按钮、输入框底色 | `#262626` |
| 边框 | `#3A3A3A` |
| 主文字 | `#D4D4D4` |
| 次要文字 | `#8A8A8A` |
| 选中行 | `#2A4A6B` |
| 悬停行 | `#2A2A2A` |

`ListView` 的 `ItemContainerStyle` 要自己写：默认透明背景、选中 `#2A4A6B`、悬停 `#2A2A2A`、无边框、内边距 `6,3,6,3`。

---

## 5. 数据与配置

配置文件 `whale.cfg`（UTF-8，逐行 `键=值`，**不要用 JSON**，避免额外依赖）：

```
volume=0.80
mode=1
folder=D:\Music\流行
folder=D:\Music\古典
```

- `volume`：0–1 的小数，用 `InvariantCulture` 解析
- `mode`：0 顺序 / 1 列表循环 / 2 单曲循环 / 3 随机
- `folder`：可多行，启动时逐行重新扫描
- 文件路径 = `exe 所在目录 + \whale.cfg`，用 `Assembly.GetExecutingAssembly().Location` 取目录

---

## 6. 元数据解析规格

只做两种格式的解析，别的格式用文件名兜底。

### ID3v2（mp3）
- 文件头 10 字节：`ID3` + 版本 2 字节 + 标志 1 字节 + **同步安全整数**（每字节低 7 位参与的 base-128）4 字节
- 帧头 10 字节：4 字节帧 ID + 4 字节大小 + 2 字节标志
- v2.4 帧大小用同步安全整数，**v2.3 用普通大端整数**（容易错，注意区分）
- 需要的帧：`TIT2` 标题、`TPE1` 歌手、`TALB` 专辑、`APIC` 封面
- 文本编码字节：0=Latin1、1=UTF-16LE、2=UTF-16BE、3=UTF-8；UTF-16 要去掉 BOM 和 `\0`
- APIC 结构：编码(1) + mime 字符串(0 结尾) + 图片类型(1) + 描述(按编码终止) + 图片数据

### FLAC
- 文件头 `fLaC`（4 字节），之后是 metadata block 序列
- 每个 block 头 4 字节：1 字节（最高位=最后一个 block，低 7 位=类型）+ 3 字节大端长度
- 类型 4 = VORBIS_COMMENT：小端 u32 vendor 长度 + vendor + 小端 u32 条目数 + 每条（小端 u32 长度 + `KEY=value`，UTF-8）
- 类型 6 = PICTURE：大端 structure —— 图片类型4 + mime长度4 + mime + 描述长度4 + 描述 + 宽高深色16 + 数据长度4 + 数据

封面：`BitmapImage` 用 `BitmapCacheOption.OnLoad` 后必须 `Freeze()`（要跨线程用）。

---

## 7. 播放引擎规格

用 `System.Windows.Media.MediaPlayer`：

- `Open(new Uri(path))` → `Play()`；`Pause()` / `Position = TimeSpan` / `Volume` (0–1)
- `NaturalDuration` 只在 `MediaOpened` 事件之后有效，之前别读
- `MediaEnded` 里按播放模式决定下一首（单曲循环则 `Position = TimeSpan.Zero` 再 Play）
- `MediaFailed` 里显示错误，别崩
- 进度用 `DispatcherTimer`（250ms）刷新，拖动进度条时设标志位暂停刷新，鼠标抬起再 seek
- 播放器能解的格式：mp3 / flac / wav / m4a / aac / wma；**ogg / opus 放不了**（Windows Media Foundation 不支持，不要承诺）

---

## 8. 必须处理的边界

- 空库、空文件夹 → 列表空着，别报错
- 坏文件、非音频文件 → 跳过或提示，不能崩
- 重复添加同一个文件夹 → 去重
- 扫描大目录 → 放后台线程（`System.Threading.Thread` + `Dispatcher.BeginInvoke` 回主线程）
- 长文件名 → `TextTrimming.CharacterEllipsis`
- 配置目录不可写（U 盘只读）→ `try/catch` 吞掉，不影响播放
- 关闭时记得 `player.Stop()` + `Close()` 再存配置

---

## 9. 交付物

```
music-player\
  src\WhalePlayer.cs      # 全部代码，单文件
  build.cmd               # 编译脚本（见第 2 节，已验证可用）
  dist\WhalePlayer.exe    # 产物
  dist\whale.cfg          # 首次运行自动生成
  README.md               # 怎么用、支持什么格式、为什么不支持 ogg/opus
```

---

## 10. 验收清单

- [ ] `build.cmd` 双击能编译出 exe，无警告也能接受，但不能报错
- [ ] 双击 exe 立刻出窗口，无控制台黑框，无报错弹窗
- [ ] 拖一个音乐文件夹进去，列表出歌，标题/歌手/专辑正确
- [ ] 双击一首歌，出声，播放按钮变暂停，进度条在走
- [ ] 拖进度条能跳转，松开后从新位置继续
- [ ] 上一首/下一首正常，播完自动下一首
- [ ] 四种播放模式都切得动、行为正确
- [ ] 搜索框输入「周」立刻只剩相关行，清空恢复
- [ ] 空格、方向键、音量键都生效
- [ ] 关掉再开，音量、模式、文件夹都还在
- [ ] 把整个 dist 文件夹拷到别的目录/U 盘，还能跑

---

## 11. 踩过的坑（照做可避开）

1. csc 的 `/r:PresentationFramework.dll` 用短名会报 `CS0006 未能找到元数据文件`，必须给 `...\WPF\` 全路径
2. `System.Xaml.dll` 在框架根目录，不在 `WPF\` 子目录
3. 源码含中文，编译要加 `/codepage:65001`
4. 用 PowerShell 启动 GUI 程序时不要接管道捕获输出，进程会一直挂着（GUI 继承了 stdout 句柄）
5. 纯代码搭 WPF 界面时，`MediaPlayer` 是 `System.Windows.Media` 里的，不是 WinForms 的
6. 播放器 `Volume` 是 0–1，界面上是 0–100，别搞混

---

## 附：核心骨架代码（能直接编译的起点，约 60 行）

```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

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
    readonly MediaPlayer player = new MediaPlayer();
    readonly DispatcherTimer timer = new DispatcherTimer();
    readonly List<string> files = new List<string>();
    ListBox list;
    Slider seek;
    Button playBtn;

    public MainWindow()
    {
        Title = "鲸鱼播放器"; Width = 820; Height = 520;
        Background = new SolidColorBrush(Color.FromRgb(0x16, 0x16, 0x16));
        Foreground = new SolidColorBrush(Color.FromRgb(0xD4, 0xD4, 0xD4));
        FontFamily = new FontFamily("Microsoft YaHei UI");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new DockPanel();
        Content = root;

        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10) };
        var open = new Button { Content = "打开文件夹", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 10, 0) };
        open.Click += (s, e) => Browse();
        top.Children.Add(open);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var bottom = new StackPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        seek = new Slider { Minimum = 0, Maximum = 1 };
        bottom.Children.Add(seek);
        playBtn = new Button { Content = "▶", Width = 46 };
        playBtn.Click += (s, e) => Toggle();
        bottom.Children.Add(playBtn);
        root.Children.Add(bottom);

        list = new ListBox { BorderThickness = new Thickness(0), Margin = new Thickness(10, 0, 10, 0) };
        list.MouseDoubleClick += (s, e) => PlaySelected();
        root.Children.Add(list);

        player.MediaEnded += (s, e) => Dispatcher.BeginInvoke(new Action(() => Step(1)));
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.Tick += (s, e) =>
        {
            if (player.NaturalDuration.HasTimeSpan)
            {
                seek.Maximum = Math.Max(1, player.NaturalDuration.TimeSpan.TotalSeconds);
                seek.Value = player.Position.TotalSeconds;
            }
        };
        timer.Start();
    }

    void Browse()
    {
        var dlg = new System.Windows.Forms.FolderBrowserDialog();
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        files.Clear();
        var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".wma", ".ogg", ".opus" };
        foreach (var f in Directory.EnumerateFiles(dlg.SelectedPath, "*", SearchOption.AllDirectories))
            if (exts.Contains(Path.GetExtension(f))) files.Add(f);
        list.Items.Clear();
        foreach (var f in files) list.Items.Add(Path.GetFileNameWithoutExtension(f));
    }

    void PlaySelected()
    {
        int i = list.SelectedIndex;
        if (i < 0 || i >= files.Count) return;
        player.Open(new Uri(files[i]));
        player.Play();
        playBtn.Content = "⏸";
    }

    void Step(int d)
    {
        if (files.Count == 0) return;
        int i = list.SelectedIndex < 0 ? 0 : (list.SelectedIndex + d + files.Count) % files.Count;
        list.SelectedIndex = i;
        PlaySelected();
    }

    void Toggle()
    {
        if (playBtn.Content as string == "⏸") { player.Pause(); playBtn.Content = "▶"; }
        else { player.Play(); playBtn.Content = "⏸"; }
    }
}
```
