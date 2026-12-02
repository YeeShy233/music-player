读 music-player\ROADMAP.md，先做第一节那四条，一项做完 append 一节到 music-player\REPORT.md。

## 工作区
- 根目录：D:\DeepSeek Harness\WORKPLACE\1\music-player
- 源码：src\WhalePlayer.cs（单文件，全部代码在里面）
- 编译：build.cmd（全文已定，别改）；产物 dist\WhalePlayer.exe；配置 dist\whale.cfg
- 别动 src\Simple.cs、dist\SimplePlayer.exe，别装任何包，别新建目录

## 环境实况（已实测，不用再摸）
- 编译器：C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe 存在，.NET Framework 4.8；WPF 程序集在 %FW%\WPF\，System.Xaml.dll 在框架根目录
- 签名证书：CN=YeJingjing WhalePlayer，指纹 C9A14FE058723044875562AD0B73DCBD94F738DC，到期 2036-11-19，Cert:\CurrentUser\My 直接可取
- ffmpeg / ffprobe：C:\Users\ysTsl\ffmpeg\bin\，已在 PATH
- 测试曲（music-player\testmusic\，ffprobe 实测）：
  - 01-whale-summer.mp3　20.0s　鲸鱼之夏 / 叶鲸鲸 / 鲸鱼之海
  - 02-tail.flac　　　　 11.0s　尾鳍的体积 / 叶鲸鲸 / 鲸鱼之海
  - 03-rice.wav　　　　　9.0s　pcm_s16le　米饭要凉了 / 叶鲸鲸 / 鲸鱼之海（标签在 LIST→INFO→INAM/IART/IPRD，文件头里 LIST 偏移 36、INFO 44、INAM 66；ReadWav 现在只读 fmt 与 data）
  - 04-other.mp3　　　　25.1s　Deep Harness / Someone / Other
- 界面截图：shot-full.png / shot-loaded.png / shot-playing.png / shot-simple.png 在根目录

## 已验过（别重验）
- 单文件能编译，build.cmd 0 error 0 warning，exe 出得来
- 界面、列表、搜索、四种播放模式、音量、拖动进度、whale.cfg 持久化都在代码层和自测里过了一遍
- 出声只在叶哥哥机器上确认过一次，别当成已经稳了

## 干活的方式
- 一次只做 ROADMAP 里一条，做完读那条的「验」照着验，再走下一项
- 每改一次：build.cmd → 重新签名（命令见 ROADMAP 第五节）→ 往 REPORT.md 末尾追加一节：改了什么、验到什么、还有什么没验
- 读源码只挑相关函数和类看，别整份 1700 行通读一遍
