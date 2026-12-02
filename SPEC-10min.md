# 鲸鱼播放器 — 十分钟版规格

把下面整段丢给写代码的 AI，让它直接出可编译的 C# 单文件。

---

## 目标
Windows 便携本地音乐播放器：一个 exe，双击就开，不装任何东西，配置写在 exe 旁的 `whale.cfg`，整个文件夹拷 U 盘还能用。界面深色、列表优先，学 foobar2000。

## 技术约束（照抄，别改）
- C# + WPF，**.NET Framework 4.8**，用系统自带 `csc.exe` 编译
- **纯 C# 代码搭界面，不要 XAML**（csc 编不了 XAML，引入 MSBuild 就违背零工具链）
- 单文件 `src\WhalePlayer.cs`，产物 `dist\WhalePlayer.exe`
- 不用 Electron / Tauri / .NET 8 self-contained / NuGet 包

## 编译脚本（实测可用）
```bat
@echo off
chcp 65001 >nul
set FW=C:\Windows\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" set FW=C:\Windows\Microsoft.NET\Framework\v4.0.30319
"%FW%\csc.exe" /nologo /target:winexe /codepage:65001 /optimize+ ^
  /out:"%~dp0dist\WhalePlayer.exe" ^
  /r:"%FW%\WPF\PresentationFramework.dll" /r:"%FW%\WPF\PresentationCore.dll" ^
  /r:"%FW%\WPF\WindowsBase.dll" /r:"%FW%\System.Xaml.dll" ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  "%~dp0src\WhalePlayer.cs"
```

入口：
```csharp
[STAThread] static void Main() {
    var app = new System.Windows.Application();
    app.Run(new MainWindow());
}
```

## 功能（就这些，别加）
1. 按钮选文件夹（`System.Windows.Forms.FolderBrowserDialog`），递归扫 mp3/flac/wav/m4a/aac/wma
2. 窗口支持拖入文件夹
3. `ListView` 四列：标题 / 歌手 / 专辑 / 时长（GridView）
4. 元数据：mp3 读 ID3v2 的 TIT2/TPE1/TALB，flac 读 VORBIS_COMMENT；读不到用文件名
5. 搜索框实时过滤（标题/歌手/专辑，不区分大小写）
6. 播放/暂停、上一首、下一首、可拖动进度条、`mm:ss / mm:ss`
7. 音量滑块 0–100（`MediaPlayer.Volume` 是 0–1）
8. 四种模式：顺序 / 列表循环 / 单曲循环 / 随机
9. 双击列表播放，空格播放暂停，←→ 快进退 5 秒，↑↓ 音量
10. 退出存音量、模式、文件夹到 `whale.cfg`，启动重新扫描

## 界面
- 窗口 1060×680，最小 760×460，居中，字体 `Microsoft YaHei UI`
- 配色：背景 `#161616`、顶栏/播放条 `#1E1E1E`、控件 `#262626`、边框 `#3A3A3A`、文字 `#D4D4D4`、次要 `#8A8A8A`、选中行 `#2A4A6B`
- 布局：上=打开按钮+库路径+搜索框，中=列表，下=进度条+时间+⏮▶⏭+模式+音量

## 播放引擎
`System.Windows.Media.MediaPlayer`：`Open(new Uri(path))` → `Play()`；`NaturalDuration` 只在 `MediaOpened` 之后读；`MediaEnded` 里按模式接下一首；进度用 `DispatcherTimer` 250ms 刷；拖动进度条时暂停刷新，鼠标松开再 seek。

## 配置格式（不要 JSON）
`whale.cfg`，逐行 `键=值`：
```
volume=0.80
mode=1
folder=D:\Music\流行
```
路径用 `Assembly.GetExecutingAssembly().Location` 取 exe 目录。

## 坑（避开）
1. `/r:PresentationFramework.dll` 写短名会报 CS0006，必须给 `...\WPF\` 全路径
2. `System.Xaml.dll` 在框架根目录，不在 `WPF\` 子目录
3. 中文源码必须 `/codepage:65001`
4. 扫描大目录放后台线程，回主线程用 `Dispatcher.BeginInvoke`
5. ogg/opus 放不了，别承诺

## 验收
- [ ] 编译一次过，出 exe
- [ ] 双击出窗，无黑框
- [ ] 拖文件夹进去，列表出歌，标签正确
- [ ] 双击出声，进度条走，能拖
- [ ] 关掉再开，音量和文件夹还在
