# WhalePlayer

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

基于 C# 与 WPF 实现的 Windows 本地音乐播放器。全部代码集中在单个源文件中，不引入第三方依赖，编译产物为约 500 KB 的原生可执行文件。

![主界面](docs/screenshots/main.png)

## 概述

WhalePlayer 面向本地曲库的日常播放场景，提供曲库管理、歌词显示、播放记录与统计等能力。界面采用深色双栏布局：左侧为音乐库导航（歌曲、专辑、歌手、我喜欢、最近播放、听歌历史、听歌热力图、文件夹），中部为曲目列表，右侧为歌词面板。

## 功能

### 播放与曲库

- 支持 mp3、flac、m4a、wav、ogg、opus，解码基于 Windows Media Foundation
- 播放模式：顺序、单曲循环、随机；支持 0.5×–2× 变速与定时关闭
- 播放列表、插队播放（下一首）、收藏、最近播放、本地关键字搜索
- 监听文件夹变化，曲库可增量更新

### 封面与歌词

- 封面来源按优先级依次为：音频内嵌封面、同目录图片（同名文件、`covers\`、`cover.jpg`、`folder.jpg`）、在线检索
- 歌词来源依次为：同目录 `.lrc`、音频内嵌歌词、在线检索
- 歌词支持逐行高亮滚动、点击定位到对应时间点；桌面歌词窗口支持拖动与滚轮缩放

### 记录与统计

- 听歌历史：记录每次播放的时间、文件路径与实际播放时长，并按周、月、年汇总
- 听歌热力图：以年度日历形式展示每日播放强度，颜色按累计时长分档
- 播放统计：按曲目统计播放次数

![听歌热力图](docs/screenshots/heatmap.png)

### 系统集成

- 全局媒体键（播放/暂停、上一首、下一首）与自定义全局快捷键
- 托盘最小化、开机自启、Windows 高 DPI 适配
- 对无法直接解码的格式，调用 ffmpeg 转码后播放
- 音量归一化：预先通过 ffmpeg `volumedetect` 计算每首曲目的增益

## 运行环境

- Windows（Windows 7 及以上一般已自带 .NET Framework 4.x）
- .NET Framework 4.x 与 Media Foundation，无需单独安装
- ffmpeg 为可选依赖，仅转码与音量归一化功能需要，可通过设置界面指定路径

## 构建

项目不依赖 Visual Studio 或 MSBuild，直接调用系统自带的 C# 编译器：

```
build.cmd
```

输出为 `dist\WhalePlayer.exe`。构建脚本按 `Framework64`、`Framework` 的顺序查找 `csc.exe`，并从 `tools\whaleplayer.ico` 读取程序图标。

## 数据与配置

所有运行时数据均存放于可执行文件所在目录，删除即恢复默认状态：

| 路径 | 说明 |
| --- | --- |
| `whale.cfg` | 配置与历史记录，每行一个 `键=值` |
| `cache\lyric\` | 在线检索得到的歌词缓存 |
| `cache\cover\` | 在线检索得到的封面缓存 |
| `gain.dat` | 各曲目的音量增益缓存 |

转码缓存独立存放于 `%LOCALAPPDATA%\WhalePlayer\cache\`。

## 实现说明

- 源码为单文件 `src\WhalePlayer.cs`，界面通过代码构建，不使用 XAML 与设计器
- 无 NuGet 依赖，仅引用 .NET Framework 自带的 WPF 与 WinForms 程序集
- 发布版本使用自签名证书（`CN=YeJingjing WhalePlayer`），在其他机器首次运行时会出现未知发布者提示

## 许可证

本项目基于 [MIT License](LICENSE) 开源。
