# WhalePlayer

一个用 C# / WPF 手写的本地音乐播放器，单文件源码、零第三方依赖，编译出来是一个几百 KB 的 exe。

界面是深色双栏：左边音乐库（歌曲 / 专辑 / 歌手 / 我喜欢 / 最近 / 我的听歌历史 / 听歌热力图 / 文件夹），中间列表，右边歌词。

![主界面](docs/screenshots/main.png)

## 功能

- 播放 mp3 / flac / m4a / wav / ogg / opus，走 Windows Media Foundation
- 三种封面来源：内嵌 → 歌曲旁的同名图 / `covers\` / `cover.jpg` / `folder.jpg` → 联网搜索
- 歌词：同名 `.lrc` → 内嵌 → 联网搜索；支持滚动高亮、点一句跳一句、桌面歌词（可拖动、滚轮改字号）
- 播放模式：顺序 / 单曲循环 / 随机；倍速 0.5×–2×；定时关闭
- 播放列表、插队「下一首播放」、收藏、最近播放、本地搜索
- 我的听歌历史：每次播放记时间、路径、听了多久，按周/月/年汇总
- 听歌热力图：过去一年的播放强度，按天着色

![听歌热力图](docs/screenshots/heatmap.png)

- 播放统计、音量归一化（ffmpeg `volumedetect` 预先算增益）、音量/封面/歌词缓存
- 全局媒体键与快捷键、开机自启、关闭到托盘、监听文件夹变化
- 播放不了的格式用 ffmpeg 后台转码后再放

## 编译

需要 .NET Framework 4.x（Windows 自带 `csc.exe`），不需要 Visual Studio。

```
build.cmd
```

产物在 `dist\WhalePlayer.exe`。图标从 `tools\whaleplayer.ico` 取，脚本里按 `Framework64` → `Framework` 的顺序找编译器。

ffmpeg 是可选的，只有转码和音量归一化会用到；程序会在设置里指定的路径、exe 同目录、`bin\`、`PATH` 里依次找。

## 配置与数据

全部落在 exe 旁边，删掉即恢复默认：

| 文件 | 内容 |
| --- | --- |
| `whale.cfg` | 所有设置和历史记录（一行一个 `键=值`） |
| `cache\lyric\` | 联网搜到的歌词缓存 |
| `cache\cover\` | 联网搜到的封面缓存 |
| `gain.dat` | 每首歌算出来的音量增益 |

转码缓存单独放在 `%LOCALAPPDATA%\WhalePlayer\cache\`。

## 说明

- 代码是单文件 `src\WhalePlayer.cs`，没有用 NuGet，也没有设计器生成的 XAML
- 发布版带自签名证书（`CN=YeJingjing WhalePlayer`），别人机器上打开会提示未知发布者
- 项目还没选开源许可证，默认保留所有权利
