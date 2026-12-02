// WhalePlayer —— 便携本地音乐播放器（单文件，纯代码 WPF，无 XAML）
// 编译：csc /target:winexe /codepage:65001 ...（见 build.cmd）
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace WhalePlayer
{
    // ------------------------------------------------------------------
    // 配色
    // ------------------------------------------------------------------
    internal static class P
    {
        public static readonly SolidColorBrush Bg = C("#161616");
        public static readonly SolidColorBrush Bar = C("#1E1E1E");
        public static readonly SolidColorBrush Ctrl = C("#262626");
        public static readonly SolidColorBrush Hover = C("#2A2A2A");
        public static readonly SolidColorBrush Press = C("#333333");
        public static readonly SolidColorBrush Border = C("#3A3A3A");
        public static readonly SolidColorBrush Text = C("#D4D4D4");
        public static readonly SolidColorBrush Sub = C("#8A8A8A");
        public static readonly SolidColorBrush Sel = C("#2A4A6B");
        public static readonly SolidColorBrush Warn = C("#E0716B");
        // 第十三轮加的三个（只加背景 / 暗字，原有色值一个没改）
        public static readonly SolidColorBrush PageBar = C("#1A1A1A");     // 页头条底
        public static readonly SolidColorBrush RowHover = C("#232323");    // 列表行悬停
        public static readonly SolidColorBrush Dim = C("#333333");         // 空状态那个大 ♪
        // 第十四轮：左栏
        public static readonly SolidColorBrush Side = C("#131313");        // 左栏底（比主背景深一档）
        public static readonly SolidColorBrush SideHl = C("#20262C");      // 左栏选中项底
        public static readonly SolidColorBrush SideHover = C("#232323");   // 左栏悬停
        public static readonly SolidColorBrush Accent = C("#4FC3D9");      // 青色（鲸鱼 / 选中竖条）
        public static readonly SolidColorBrush LogoBox = C("#1E3A4A");     // 左栏品牌方块底
        public static readonly SolidColorBrush SideText = C("#A8A8A8");    // 左栏未选中文字
        public static readonly SolidColorBrush SideSub = C("#6E6E6E");     // 左栏次级文字 / 数量
        public static readonly SolidColorBrush SideLine = C("#262626");    // 左栏底部那条分隔线
        // 第二十轮：听歌热力图四档（最低一档直接用 Ctrl）
        public static readonly SolidColorBrush Heat1 = C("#24424A");
        public static readonly SolidColorBrush Heat2 = C("#2E5E6B");
        public static readonly SolidColorBrush Heat3 = C("#3B8496");
        public static readonly SolidColorBrush Heat4 = C("#4FC3D9");

        private static SolidColorBrush C(string hex)
        {
            Color c = (Color)ColorConverter.ConvertFromString(hex);
            SolidColorBrush b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }

    // ------------------------------------------------------------------
    // 曲目
    // ------------------------------------------------------------------
    public class Track : INotifyPropertyChanged
    {
        private TimeSpan length;
        private bool hasLength;
        private bool fav;
        private bool playingRow;      // 当前正在播的这首（只给列表画高亮用，不参与播放逻辑）

        public string FilePath { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string Album { get; set; }
        public int Order { get; set; }
        public int SampleRate { get; set; }   // 0 = 读不到
        public bool HasLength { get { return hasLength; } }
        public TimeSpan Length { get { return length; } }
        public string DurationText { get { return hasLength ? Fmt(length) : "--:--"; } }

        // 收藏：列表那列绑 FavText，空白 = 没收藏
        public bool Fav
        {
            get { return fav; }
            set
            {
                if (fav == value) return;
                fav = value;
                Raise("Fav");
                Raise("FavText");
            }
        }

        public string FavText { get { return fav ? "♥" : ""; } }

        // 正在播放：列表行左边那条竖线和标题加粗都绑这个
        public bool Playing
        {
            get { return playingRow; }
            set
            {
                if (playingRow == value) return;
                playingRow = value;
                Raise("Playing");
            }
        }

        // 最近播放：最近视图那一列，时间用字符串，排序用 Ticks
        public string RecentText { get; set; }
        public long RecentTicks { get; set; }

        public event PropertyChangedEventHandler PropertyChanged;

        public void ApplyMeta(string title, string artist, string album)
        {
            Title = title;
            Artist = artist;
            Album = album;
            Raise("Title");
            Raise("Artist");
            Raise("Album");
        }

        public void SetLength(TimeSpan t)
        {
            if (t.TotalSeconds <= 0) return;
            length = t;
            hasLength = true;
            Raise("Length");
            Raise("HasLength");
            Raise("DurationText");
        }

        private void Raise(string n)
        {
            PropertyChangedEventHandler h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(n));
        }

        public static string Fmt(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            int total = (int)Math.Floor(t.TotalSeconds);
            return (total / 60).ToString("00", CultureInfo.InvariantCulture) + ":" +
                   (total % 60).ToString("00", CultureInfo.InvariantCulture);
        }
    }

    // ------------------------------------------------------------------
    // 标签读取（mp3: ID3v2 / flac: VORBIS_COMMENT / wav: fmt+data）
    // ------------------------------------------------------------------
    internal static class Tagger
    {
        private static readonly HashSet<string> Exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // ogg/opus 入库是可以的，播的时候嗅探出来不认就转一份
            ".mp3", ".flac", ".wav", ".m4a", ".aac", ".wma", ".ogg", ".opus"
        };

        private static readonly int[] BrMpeg1L1 = { 0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448 };
        private static readonly int[] BrMpeg1L2 = { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384 };
        private static readonly int[] BrMpeg1L3 = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 };
        private static readonly int[] BrMpeg2L1 = { 0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256 };
        private static readonly int[] BrMpeg2L23 = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 };
        private static readonly int[] SrMpeg1 = { 44100, 48000, 32000, 0 };
        private static readonly int[] SrMpeg2 = { 22050, 24000, 16000, 0 };
        private static readonly int[] SrMpeg25 = { 11025, 12000, 8000, 0 };

        private static Encoding gbk;

        private static Encoding Gbk
        {
            get
            {
                if (gbk == null)
                {
                    try { gbk = Encoding.GetEncoding(936); }
                    catch { gbk = Encoding.UTF8; }
                }
                return gbk;
            }
        }

        private static Encoding latin1;

        private static Encoding Latin1
        {
            get
            {
                if (latin1 == null)
                {
                    // MP4 的 atom 类型是原始字节（如 ©nam 的 0xA9），ASCII 会把 0xA9 变成 '?'
                    try { latin1 = Encoding.GetEncoding(28591); }
                    catch { latin1 = Encoding.ASCII; }
                }
                return latin1;
            }
        }

        public static bool IsAudio(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return Exts.Contains(Path.GetExtension(path));
        }

        // 读文件头判断真实格式，不相信扩展名（返回空串 = 认不出 / 读不到）
        // 注意：库里这批假 mp3 前面挂着 ID3v2 标签，真正的 OggS 在标签之后，
        // 所以看见 ID3 还得跳过标签再判一次，不能直接当 mp3
        public static string SniffFormat(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    byte[] b = new byte[12];
                    int n = ReadHead(fs, b, 12);
                    if (n < 4) return "";

                    bool looksId3 = (b[0] == 0x49 && b[1] == 0x44 && b[2] == 0x33);   // "ID3"
                    string fmt = HeaderFormat(b, n);
                    if (!looksId3) return fmt;

                    // 跳过 ID3v2：第 6~9 字节是 syncsafe 长度
                    if (n >= 10)
                    {
                        int size = ((b[6] & 0x7F) << 21) | ((b[7] & 0x7F) << 14) | ((b[8] & 0x7F) << 7) | (b[9] & 0x7F);
                        long pos = 10L + size + (((b[5] & 0x10) != 0) ? 10 : 0);   // 带 footer 再加 10
                        try
                        {
                            if (pos > 0 && pos < fs.Length)
                            {
                                fs.Position = pos;
                                byte[] p = new byte[12];
                                int pn = ReadHead(fs, p, 12);
                                string inner = HeaderFormat(p, pn);
                                if (inner.Length > 0 && inner != "mp3") return inner;
                            }
                        }
                        catch
                        {
                        }
                    }
                    return "mp3";
                }
            }
            catch
            {
                // 打不开就当认不出，别把播放流程拖崩
            }
            return "";
        }

        private static int ReadHead(Stream s, byte[] buf, int len)
        {
            int n = 0;
            while (n < len)
            {
                int r = s.Read(buf, n, len - n);
                if (r <= 0) break;
                n += r;
            }
            return n;
        }

        // 只看这 12 个字节：OggS / fLaC / RIFF / ID3 / 裸帧 / ftyp / ASF
        private static string HeaderFormat(byte[] b, int n)
        {
            if (n < 4) return "";
            if (b[0] == 0x4F && b[1] == 0x67 && b[2] == 0x67 && b[3] == 0x53) return "ogg";
            if (b[0] == 0x66 && b[1] == 0x4C && b[2] == 0x61 && b[3] == 0x43) return "flac";
            if (b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46) return "wav";
            if (b[0] == 0x49 && b[1] == 0x44 && b[2] == 0x33) return "mp3";       // ID3 开头的 mp3
            if (b[0] == 0xFF && (b[1] == 0xFB || b[1] == 0xF3 || b[1] == 0xF2)) return "mp3";
            if (n >= 8 && b[4] == 0x66 && b[5] == 0x74 && b[6] == 0x79 && b[7] == 0x70) return "m4a";
            if (b[0] == 0x30 && b[1] == 0x26 && b[2] == 0xB2 && b[3] == 0x75) return "wma";
            return "";
        }

        // WPF 的 MediaPlayer（Media Foundation）认得哪种
        public static bool FormatPlayable(string fmt)
        {
            if (string.IsNullOrEmpty(fmt)) return false;
            switch (fmt.ToLowerInvariant())
            {
                case "mp3":
                case "flac":
                case "wav":
                case "m4a":
                case "aac":
                case "wma":
                    return true;
            }
            return false;
        }

        public static Track Build(string path)
        {
            Track t = new Track();
            t.FilePath = path;
            t.Title = Path.GetFileNameWithoutExtension(path);
            t.Artist = "";
            t.Album = "";
            try
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (ext == ".mp3") ReadMp3(fs, t);
                    else if (ext == ".flac") ReadFlac(fs, t);
                    else if (ext == ".wav") ReadWav(fs, t);
                    else if (ext == ".m4a" || ext == ".mp4") ReadM4a(fs, t);
                    else if (ext == ".ogg" || ext == ".opus") ReadOgg(fs, t);
                }
            }
            catch
            {
                // 坏文件 / 被占用：只保留文件名，不抛
            }
            if (string.IsNullOrEmpty(t.Title) || t.Title.Trim().Length == 0)
                t.Title = Path.GetFileNameWithoutExtension(path);
            if (t.Title == null) t.Title = "";
            if (t.Artist == null) t.Artist = "";
            if (t.Album == null) t.Album = "";
            return t;
        }

        private static int ReadFull(Stream s, byte[] buf, int off, int len)
        {
            int done = 0;
            while (done < len)
            {
                int n = s.Read(buf, off + done, len - done);
                if (n <= 0) break;
                done += n;
            }
            return done;
        }

        internal static string Clean(string s)
        {
            if (s == null) return "";
            int z = s.IndexOf('\0');
            if (z >= 0) s = s.Substring(0, z);
            return s.Trim();
        }

        // ---------------- mp3 ----------------
        // 遍历 ID3v2 帧：want(ver,id) 决定要不要读正文，visit 收正文。
        // 返回音频起始偏移（没有 ID3 头时为 0）。
        internal static long WalkMp3Frames(Stream s, Func<int, string, bool> want, Action<int, string, byte[], int> visit)
        {
            long audioStart = 0;
            try
            {
                if (s.Length < 10) return 0;
                byte[] head = new byte[10];
                if (ReadFull(s, head, 0, 10) < 10) return 0;
                if (head[0] != 'I' || head[1] != 'D' || head[2] != '3') return 0;
                int ver = head[3];
                int flags = head[5];
                long size = ((long)head[6] << 21) | ((long)head[7] << 14) | ((long)head[8] << 7) | head[9];
                long start = 10;
                if ((flags & 0x10) != 0) size += 10; // footer
                long end = start + size;
                if (end > s.Length || end < start) end = s.Length;
                audioStart = end;

                s.Position = start;

                // 扩展头
                if ((flags & 0x40) != 0 && ver >= 3)
                {
                    byte[] eh = new byte[4];
                    if (ReadFull(s, eh, 0, 4) == 4)
                    {
                        long esz;
                        if (ver == 4)
                            esz = ((long)(eh[0] & 0x7F) << 21) + ((long)(eh[1] & 0x7F) << 14) + ((long)(eh[2] & 0x7F) << 7) + (long)(eh[3] & 0x7F);
                        else
                            esz = ((long)eh[0] << 24) | ((long)eh[1] << 16) | ((long)eh[2] << 8) | (long)eh[3];
                        if (esz > 0 && esz < end - s.Position)
                            s.Position += (ver == 4 ? esz - 4 : esz);
                    }
                }

                int hdrLen = ver == 2 ? 6 : 10;
                byte[] buf = new byte[10];
                while (s.Position + hdrLen <= end)
                {
                    if (ReadFull(s, buf, 0, hdrLen) < hdrLen) break;
                    string id;
                    long fsize;
                    if (ver == 2)
                    {
                        id = Encoding.ASCII.GetString(buf, 0, 3);
                        fsize = ((long)buf[3] << 16) | ((long)buf[4] << 8) | (long)buf[5];
                    }
                    else
                    {
                        id = Encoding.ASCII.GetString(buf, 0, 4);
                        long plain = ((long)buf[4] << 24) | ((long)buf[5] << 16) | ((long)buf[6] << 8) | (long)buf[7];
                        if (ver == 4)
                        {
                            long sync = ((long)(buf[4] & 0x7F) << 21) + ((long)(buf[5] & 0x7F) << 14) +
                                        ((long)(buf[6] & 0x7F) << 7) + (long)(buf[7] & 0x7F);
                            fsize = (sync > 0 && s.Position + sync <= end) ? sync : plain;
                        }
                        else fsize = plain;
                    }
                    if (id.Length == 0 || id.Trim('\0').Length == 0) break;
                    if (fsize <= 0 || s.Position + fsize > end) break;

                    if (want != null && want(ver, id))
                    {
                        byte[] body = new byte[fsize];
                        int got = ReadFull(s, body, 0, (int)fsize);
                        if (visit != null) visit(ver, id, body, got);
                    }
                    else
                    {
                        s.Position += fsize;
                    }
                }
            }
            catch
            {
                // 标签损坏时继续尝试估算时长
            }
            return audioStart;
        }

        private static void ReadMp3(Stream s, Track t)
        {
            long audioStart = WalkMp3Frames(s,
                delegate(int ver, string id)
                {
                    return id == "TIT2" || id == "TPE1" || id == "TALB" || id == "TLEN" ||
                           id == "TT2" || id == "TP1" || id == "TAL" || id == "TLE";
                },
                delegate(int ver, string id, byte[] body, int got)
                {
                    string val = DecodeText(body, 0, got);
                    if (id == "TIT2" || id == "TT2") { if (val.Length > 0) t.Title = val; }
                    else if (id == "TPE1" || id == "TP1") { if (val.Length > 0) t.Artist = val; }
                    else if (id == "TALB" || id == "TAL") { if (val.Length > 0) t.Album = val; }
                    else
                    {
                        int ms;
                        if (int.TryParse(val.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ms) && ms > 0)
                            t.SetLength(TimeSpan.FromMilliseconds(ms));
                    }
                });
            if (!t.HasLength) EstimateMp3(s, t, audioStart);
            if (t.SampleRate <= 0) t.SampleRate = Mp3SampleRate(s, audioStart);
        }

        // 只取第一个合法帧头的采样率（有 TLEN 标签时 EstimateMp3 不会跑，这里兜底读一次）
        private static int Mp3SampleRate(Stream s, long audioStart)
        {
            try
            {
                long len = s.Length;
                if (audioStart < 0) audioStart = 0;
                if (len <= audioStart + 4) return 0;
                long left = len - audioStart;
                int cap = (int)Math.Min(65536L, left);
                byte[] buf = new byte[cap];
                s.Position = audioStart;
                int got = ReadFull(s, buf, 0, cap);
                for (int i = 0; i + 4 < got; i++)
                {
                    if (buf[i] != 0xFF || (buf[i + 1] & 0xE0) != 0xE0) continue;
                    int verBits = (buf[i + 1] >> 3) & 0x03;
                    int layBits = (buf[i + 1] >> 1) & 0x03;
                    int brIdx = (buf[i + 2] >> 4) & 0x0F;
                    int srIdx = (buf[i + 2] >> 2) & 0x03;
                    if (verBits == 1 || layBits == 0 || brIdx == 0 || brIdx == 15 || srIdx == 3) continue;
                    bool mpeg1 = verBits == 3;
                    int sr = mpeg1 ? SrMpeg1[srIdx] : (verBits == 2 ? SrMpeg2[srIdx] : SrMpeg25[srIdx]);
                    if (sr > 0) return sr;
                }
            }
            catch
            {
            }
            return 0;
        }

        private static string DecodeText(byte[] d, int off, int len)
        {
            if (d == null || len <= 0 || off >= d.Length) return "";
            return TextByEncoding(d[off], d, off + 1, len - 1);
        }

        // 按 ID3 编码字节解一段文本（0=ISO-8859-1 但中文常实为 GBK、1=UTF-16 BOM、2=UTF-16BE、3=UTF-8）
        internal static string TextByEncoding(byte enc, byte[] d, int off, int len)
        {
            if (d == null || len <= 0 || off < 0 || off >= d.Length) return "";
            int n = len;
            if (off + n > d.Length) n = d.Length - off;
            if (n <= 0) return "";

            Encoding e;
            if (enc == 1) e = Encoding.Unicode;
            else if (enc == 2) e = Encoding.BigEndianUnicode;
            else if (enc == 3) e = Encoding.UTF8;
            else
            {
                bool high = false;
                for (int i = 0; i < n; i++)
                {
                    if (d[off + i] >= 0x80) { high = true; break; }
                }
                // 中文 mp3 常见 0 号编码但实际写的是 GBK
                e = high ? Gbk : Encoding.ASCII;
            }
            try { return Clean(e.GetString(d, off, n)); }
            catch { return ""; }
        }

        private static string DecodeInfoText(byte[] d, int off, int len)
        {
            if (d == null || len <= 0) return "";
            int n = len;
            while (n > 0 && d[off + n - 1] == 0) n--;
            if (n <= 0) return "";
            try { return Clean(new UTF8Encoding(false, true).GetString(d, off, n)); }
            catch { }
            try { return Clean(Gbk.GetString(d, off, n)); }
            catch { return ""; }
        }

        private static void EstimateMp3(Stream s, Track t, long audioStart)
        {
            try
            {
                long len = s.Length;
                if (audioStart < 0) audioStart = 0;
                if (len <= audioStart + 4) return;
                long left = len - audioStart;
                int cap = (int)Math.Min(65536L, left);
                byte[] buf = new byte[cap];
                s.Position = audioStart;
                int got = ReadFull(s, buf, 0, cap);

                for (int i = 0; i + 4 < got; i++)
                {
                    if (buf[i] != 0xFF || (buf[i + 1] & 0xE0) != 0xE0) continue;
                    int verBits = (buf[i + 1] >> 3) & 0x03;   // 3=MPEG1 2=MPEG2 0=MPEG2.5
                    int layBits = (buf[i + 1] >> 1) & 0x03;   // 3=L1 2=L2 1=L3
                    int brIdx = (buf[i + 2] >> 4) & 0x0F;
                    int srIdx = (buf[i + 2] >> 2) & 0x03;
                    int pad = (buf[i + 2] >> 1) & 0x01;
                    int chanMode = (buf[i + 3] >> 6) & 0x03;
                    if (verBits == 1 || layBits == 0 || brIdx == 0 || brIdx == 15 || srIdx == 3) continue;

                    bool mpeg1 = verBits == 3;
                    int[] brTab;
                    if (mpeg1) brTab = layBits == 3 ? BrMpeg1L1 : (layBits == 2 ? BrMpeg1L2 : BrMpeg1L3);
                    else brTab = layBits == 3 ? BrMpeg2L1 : BrMpeg2L23;
                    int bitrate = brTab[brIdx] * 1000;
                    int sr = mpeg1 ? SrMpeg1[srIdx] : (verBits == 2 ? SrMpeg2[srIdx] : SrMpeg25[srIdx]);
                    if (bitrate <= 0 || sr <= 0) continue;
                    if (t.SampleRate <= 0) t.SampleRate = sr;

                    int spf = layBits == 3 ? 384 : (layBits == 2 ? 1152 : (mpeg1 ? 1152 : 576));

                    // Xing / Info（VBR 帧数）优先
                    int sideInfo = mpeg1 ? (chanMode == 3 ? 17 : 32) : (chanMode == 3 ? 9 : 17);
                    int xOff = i + 4 + sideInfo;
                    if (xOff + 12 < got)
                    {
                        string tag = Encoding.ASCII.GetString(buf, xOff, 4);
                        if (tag == "Xing" || tag == "Info")
                        {
                            int fl = (buf[xOff + 4] << 24) | (buf[xOff + 5] << 16) | (buf[xOff + 6] << 8) | buf[xOff + 7];
                            if ((fl & 0x01) != 0)
                            {
                                int frames = (buf[xOff + 8] << 24) | (buf[xOff + 9] << 16) | (buf[xOff + 10] << 8) | buf[xOff + 11];
                                if (frames > 0)
                                {
                                    t.SetLength(TimeSpan.FromSeconds((double)frames * spf / sr));
                                    return;
                                }
                            }
                        }
                    }

                    // CBR 估算
                    double cbr = (left - i) * 8.0 / bitrate;
                    if (cbr > 0 && cbr < 86400) t.SetLength(TimeSpan.FromSeconds(cbr));
                    return;
                }
            }
            catch
            {
            }
        }

        // ---------------- flac ----------------
        // 遍历元数据块：type 0（STREAMINFO，只给前 34 字节）与 type 4（Vorbis comment，整块）交给 visit，其余跳过
        internal static void WalkFlacBlocks(Stream s, Action<int, byte[], int> visit)
        {
            try
            {
                byte[] mark = new byte[4];
                s.Position = 0;
                if (ReadFull(s, mark, 0, 4) < 4) return;
                // 有的 flac 前面挂着 ID3v2（库里 `算什么男人.flac` 就是），跳过再认 fLaC
                if (mark[0] == 'I' && mark[1] == 'D' && mark[2] == '3')
                {
                    if (SkipId3(s) <= 0) return;
                    if (ReadFull(s, mark, 0, 4) < 4) return;
                }
                if (mark[0] != 'f' || mark[1] != 'L' || mark[2] != 'a' || mark[3] != 'C') return;

                byte[] hdr = new byte[4];
                while (s.Position + 4 <= s.Length)
                {
                    if (ReadFull(s, hdr, 0, 4) < 4) return;
                    bool last = (hdr[0] & 0x80) != 0;
                    int type = hdr[0] & 0x7F;
                    int blen = (hdr[1] << 16) | (hdr[2] << 8) | hdr[3];
                    if (blen < 0 || s.Position + blen > s.Length) return;

                    if (type == 0 && blen >= 34)
                    {
                        byte[] b = new byte[34];
                        if (ReadFull(s, b, 0, 34) < 34) return;
                        if (visit != null) visit(0, b, 34);
                        s.Position += blen - 34;
                    }
                    else if (type == 4 && blen > 8)
                    {
                        byte[] b = new byte[blen];
                        int got = ReadFull(s, b, 0, blen);
                        if (got >= 8 && visit != null) visit(4, b, got);
                    }
                    else
                    {
                        s.Position += blen;
                    }
                    if (last) break;
                }
            }
            catch
            {
            }
        }

        // 解析 Vorbis comment 正文（不含块头），键统一大写塞进 into；标签读不出来就少几个键，不抛
        internal static void ParseVorbisComment(byte[] b, int got, Dictionary<string, string> into)
        {
            if (b == null || into == null || got < 8) return;
            int vlen = b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24);
            int pos = 4 + vlen;
            if (pos + 4 > got) return;
            int count = b[pos] | (b[pos + 1] << 8) | (b[pos + 2] << 16) | (b[pos + 3] << 24);
            pos += 4;
            for (int i = 0; i < count && pos + 4 <= got; i++)
            {
                int elen = b[pos] | (b[pos + 1] << 8) | (b[pos + 2] << 16) | (b[pos + 3] << 24);
                pos += 4;
                if (elen < 0 || pos + elen > got) break;
                string entry = Encoding.UTF8.GetString(b, pos, elen);
                pos += elen;
                int eq = entry.IndexOf('=');
                if (eq <= 0) continue;
                string key = entry.Substring(0, eq).Trim().ToUpperInvariant();
                string val = Clean(entry.Substring(eq + 1));
                if (val.Length == 0) continue;
                into[key] = val;
            }
        }

        // ---------------- ogg / opus ----------------
        // 有的文件前面挂着 ID3v2（库里这几个 .ogg / .flac 都是），返回跳过的字节数
        internal static long SkipId3(Stream s)
        {
            try
            {
                byte[] h = new byte[10];
                s.Position = 0;
                if (ReadFull(s, h, 0, 10) < 10) { s.Position = 0; return 0; }
                if (h[0] != 'I' || h[1] != 'D' || h[2] != '3') { s.Position = 0; return 0; }
                long size = ((h[6] & 0x7F) << 21) | ((h[7] & 0x7F) << 14) | ((h[8] & 0x7F) << 7) | (h[9] & 0x7F);
                long pos = 10 + size + (((h[5] & 0x10) != 0) ? 10 : 0);   // 带 footer 再加 10
                if (pos <= 0 || pos >= s.Length) { s.Position = 0; return 0; }
                s.Position = pos;
                return pos;
            }
            catch
            {
                try { s.Position = 0; }
                catch { }
                return 0;
            }
        }

        // 读一整页：页头 27 + 段表 + 数据；读不动返回 null（调用方自己退出）
        private static byte[] ReadOggPage(Stream s, out int dataLen)
        {
            dataLen = 0;
            byte[] h = new byte[27];
            if (ReadFull(s, h, 0, 27) < 27) return null;
            if (h[0] != 'O' || h[1] != 'g' || h[2] != 'g' || h[3] != 'S') return null;

            int segs = h[26];
            int total = 0;
            if (segs > 0)
            {
                byte[] st = new byte[segs];
                if (ReadFull(s, st, 0, segs) < segs) return null;
                for (int i = 0; i < segs; i++) total += st[i];
            }
            if (total <= 0) return new byte[0];
            if (s.Position + total > s.Length) return null;
            byte[] d = new byte[total];
            int got = ReadFull(s, d, 0, total);
            if (got <= 0) return null;
            dataLen = got;
            return d;
        }

        // 从文件尾 64KB 里往前找最后一个 OggS，返回 granule（找不到 / 是 -1 就返回 -1）
        private static long LastOggGranule(Stream s)
        {
            try
            {
                long len = s.Length;
                int win = (int)Math.Min(65536L, len);
                if (win < 14) return -1;
                byte[] b = new byte[win];
                s.Position = len - win;
                int got = ReadFull(s, b, 0, win);
                if (got < 14) return -1;
                for (int i = got - 14; i >= 0; i--)
                {
                    if (b[i] != 'O' || b[i + 1] != 'g' || b[i + 2] != 'g' || b[i + 3] != 'S') continue;
                    long g = 0;
                    for (int k = 7; k >= 0; k--) g = (g << 8) | (long)b[i + 6 + k];
                    if (g > 0) return g;
                }
            }
            catch
            {
            }
            return -1;
        }

        // Vorbis comment 正文：键统一大写，同一个键出现多次就用 ; 合并
        private static void ParseOggComment(byte[] b, int off, int got, Dictionary<string, string> into)
        {
            if (b == null || into == null) return;
            int pos = off;
            if (pos + 4 > got) return;
            int vlen = b[pos] | (b[pos + 1] << 8) | (b[pos + 2] << 16) | (b[pos + 3] << 24);
            pos += 4 + vlen;
            if (pos < 0 || pos + 4 > got) return;
            int count = b[pos] | (b[pos + 1] << 8) | (b[pos + 2] << 16) | (b[pos + 3] << 24);
            pos += 4;
            for (int i = 0; i < count && pos + 4 <= got; i++)
            {
                int elen = b[pos] | (b[pos + 1] << 8) | (b[pos + 2] << 16) | (b[pos + 3] << 24);
                pos += 4;
                if (elen < 0 || pos + elen > got) break;
                string entry = Encoding.UTF8.GetString(b, pos, elen);
                pos += elen;
                int eq = entry.IndexOf('=');
                if (eq <= 0) continue;
                string key = entry.Substring(0, eq).Trim().ToUpperInvariant();
                string val = Clean(entry.Substring(eq + 1));
                if (val.Length == 0) continue;
                string old;
                if (into.TryGetValue(key, out old) && old.Length > 0 && old.IndexOf(val, StringComparison.OrdinalIgnoreCase) < 0)
                    into[key] = old + ";" + val;
                else
                    into[key] = val;
            }
        }

        private static void ReadOgg(Stream s, Track t)
        {
            try
            {
                long start = SkipId3(s);
                if (start >= s.Length) return;

                int sampleRate = 0;
                bool opus = false;
                string fmt = "";                    // "vorbis" / "opus"
                Dictionary<string, string> cm = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                // 前几页里找识别头和注释头（opus 的注释通常在第 2 页，vorbis 也是）
                for (int page = 0; page < 4; page++)
                {
                    int len;
                    byte[] d = ReadOggPage(s, out len);
                    if (d == null) break;
                    if (len < 12) continue;

                    if (fmt.Length == 0)
                    {
                        // \x01vorbis + version(4) + channels(1) + sample_rate(4 小端)
                        if (d[0] == 0x01 && d[1] == 'v' && d[2] == 'o' && d[3] == 'r' && d[4] == 'b' && d[5] == 'i' && d[6] == 's' && len >= 16)
                        {
                            fmt = "vorbis";
                            sampleRate = d[12] | (d[13] << 8) | (d[14] << 16) | (d[15] << 24);
                            continue;
                        }
                        // OpusHead + version(1) + channels(1) + pre_skip(2) + input_sample_rate(4)
                        if (len >= 16 && d[0] == 'O' && d[1] == 'p' && d[2] == 'u' && d[3] == 's' &&
                            d[4] == 'H' && d[5] == 'e' && d[6] == 'a' && d[7] == 'd')
                        {
                            fmt = "opus";
                            opus = true;
                            sampleRate = d[12] | (d[13] << 8) | (d[14] << 16) | (d[15] << 24);
                            if (sampleRate <= 0) sampleRate = 48000;
                            continue;
                        }
                    }

                    // 注释包：vorbis 是 \x03vorbis（7 字节头），opus 是 OpusTags（8 字节头）
                    if (d[0] == 0x03 && len > 7 && d[1] == 'v' && d[2] == 'o' && d[3] == 'r' && d[4] == 'b' && d[5] == 'i' && d[6] == 's')
                    {
                        ParseOggComment(d, 7, len, cm);
                        break;
                    }
                    if (len > 8 && d[0] == 'O' && d[1] == 'p' && d[2] == 'u' && d[3] == 's' &&
                        d[4] == 'T' && d[5] == 'a' && d[6] == 'g' && d[7] == 's')
                    {
                        ParseOggComment(d, 8, len, cm);
                        break;
                    }
                }

                string v;
                if (cm.TryGetValue("TITLE", out v)) t.Title = v;
                if (cm.TryGetValue("ARTIST", out v)) t.Artist = v;
                if (cm.TryGetValue("ALBUM", out v)) t.Album = v;
                if (sampleRate > 0) t.SampleRate = sampleRate;

                // 时长：最后一个 OggS 的 granule / 采样率
                long g = LastOggGranule(s);
                if (g > 0)
                {
                    int sr = opus ? 48000 : sampleRate;
                    if (sr > 0) t.SetLength(TimeSpan.FromSeconds((double)g / sr));
                }
            }
            catch
            {
                // 任何一步读不出来就算了，标题会退回文件名
            }
        }

        private static void ReadFlac(Stream s, Track t)
        {
            WalkFlacBlocks(s, delegate(int type, byte[] b, int got)
            {
                if (type == 0)
                {
                    int sr = (b[10] << 12) | (b[11] << 4) | (b[12] >> 4);
                    long total = ((long)(b[13] & 0x0F) << 32) | ((long)b[14] << 24) | ((long)b[15] << 16) |
                                 ((long)b[16] << 8) | b[17];
                    if (sr > 0)
                    {
                        t.SampleRate = sr;
                        if (total > 0) t.SetLength(TimeSpan.FromSeconds((double)total / sr));
                    }
                    return;
                }
                Dictionary<string, string> cm = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                ParseVorbisComment(b, got, cm);
                string v;
                if (cm.TryGetValue("TITLE", out v)) t.Title = v;
                if (cm.TryGetValue("ARTIST", out v)) t.Artist = v;
                if (cm.TryGetValue("ALBUM", out v)) t.Album = v;
            });
        }

        // ---------------- wav ----------------
        private static void ReadWav(Stream s, Track t)
        {
            try
            {
                s.Position = 0;
                byte[] h = new byte[12];
                if (ReadFull(s, h, 0, 12) < 12) return;
                if (h[0] != 'R' || h[1] != 'I' || h[2] != 'F' || h[3] != 'F') return;

                long byteRate = 0;
                long dataSize = 0;
                byte[] c = new byte[8];
                while (s.Position + 8 <= s.Length)
                {
                    if (ReadFull(s, c, 0, 8) < 8) break;
                    string id = Encoding.ASCII.GetString(c, 0, 4);
                    long sz = (uint)(c[4] | (c[5] << 8) | (c[6] << 16) | (c[7] << 24));

                    if (id == "fmt " && sz >= 16)
                    {
                        int take = (int)Math.Min(sz, 40L);
                        byte[] f = new byte[take];
                        int got = ReadFull(s, f, 0, take);
                        if (got >= 16)
                        {
                            byteRate = (uint)(f[8] | (f[9] << 8) | (f[10] << 16) | (f[11] << 24));
                            t.SampleRate = f[4] | (f[5] << 8) | (f[6] << 16) | (f[7] << 24);
                        }
                        long rest = sz - got;
                        if (rest > 0) s.Position += rest;
                    }
                    else if (id == "LIST" && sz >= 4)
                    {
                        long end = s.Position + sz;
                        if (end > s.Length) end = s.Length;
                        byte[] lt = new byte[4];
                        if (ReadFull(s, lt, 0, 4) == 4 && lt[0] == 'I' && lt[1] == 'N' && lt[2] == 'F' && lt[3] == 'O')
                        {
                            byte[] sub = new byte[8];
                            while (s.Position + 8 <= end)
                            {
                                if (ReadFull(s, sub, 0, 8) < 8) break;
                                string sid = Encoding.ASCII.GetString(sub, 0, 4);
                                long ssz = (uint)(sub[4] | (sub[5] << 8) | (sub[6] << 16) | (sub[7] << 24));
                                if (ssz <= 0 || s.Position + ssz > end) break;
                                byte[] body = new byte[ssz];
                                int got = ReadFull(s, body, 0, (int)ssz);
                                string val = DecodeInfoText(body, 0, got);
                                if (val.Length > 0)
                                {
                                    if (sid == "INAM") t.Title = val;
                                    else if (sid == "IART") t.Artist = val;
                                    else if (sid == "IPRD") t.Album = val;
                                }
                                if ((ssz & 1) != 0 && s.Position < end) s.Position += 1;
                            }
                        }
                        s.Position = end;
                        if ((sz & 1) != 0) s.Position += 1;
                    }
                    else if (id == "data")
                    {
                        long avail = s.Length - s.Position;
                        dataSize = (sz > 0 && sz <= avail) ? sz : avail;
                        break;
                    }
                    else
                    {
                        s.Position += sz + (sz & 1);
                    }
                }
                if (byteRate > 0 && dataSize > 0)
                    t.SetLength(TimeSpan.FromSeconds((double)dataSize / byteRate));
            }
            catch
            {
            }
        }

        // ---------------- m4a / mp4 ----------------
        private static void ReadM4a(Stream s, Track t)
        {
            try
            {
                string nam = ReadM4aText(FindM4aBox(s, 0, s.Length, "©nam"));
                if (nam.Length > 0) t.Title = nam;
                string art = ReadM4aText(FindM4aBox(s, 0, s.Length, "©ART"));
                if (art.Length > 0) t.Artist = art;
                string alb = ReadM4aText(FindM4aBox(s, 0, s.Length, "©alb"));
                if (alb.Length > 0) t.Album = alb;

                // 时长：moov → mvhd
                byte[] mvhd = FindM4aBox(s, 0, s.Length, "mvhd");
                if (mvhd != null && mvhd.Length >= 20)
                {
                    int ver = mvhd[0];
                    long timescale = 0;
                    long duration = 0;
                    if (ver == 1 && mvhd.Length >= 32)
                    {
                        timescale = ((long)mvhd[20] << 24) | ((long)mvhd[21] << 16) | ((long)mvhd[22] << 8) | (long)mvhd[23];
                        duration = ((long)mvhd[24] << 56) | ((long)mvhd[25] << 48) | ((long)mvhd[26] << 40) | ((long)mvhd[27] << 32) |
                                   ((long)mvhd[28] << 24) | ((long)mvhd[29] << 16) | ((long)mvhd[30] << 8) | (long)mvhd[31];
                    }
                    else
                    {
                        timescale = ((long)mvhd[12] << 24) | ((long)mvhd[13] << 16) | ((long)mvhd[14] << 8) | (long)mvhd[15];
                        duration = ((long)mvhd[16] << 24) | ((long)mvhd[17] << 16) | ((long)mvhd[18] << 8) | (long)mvhd[19];
                    }
                    if (timescale > 0 && duration > 0)
                        t.SetLength(TimeSpan.FromSeconds((double)duration / timescale));
                }
            }
            catch
            {
                // 标签损坏：退回文件名，不抛
            }
        }

        internal static string ReadM4aText(byte[] payload)
        {
            if (payload == null || payload.Length < 16) return "";
            // ilst 里的项：payload 是 data box = size(4)+"data"(4)+type(4)+locale(4)+文本
            if (payload[4] != 'd' || payload[5] != 'a' || payload[6] != 't' || payload[7] != 'a') return "";
            int type = BE32(payload, 8);
            int off = 16;
            if (off >= payload.Length) return "";
            int n = payload.Length - off;
            try
            {
                if (type == 2)
                {
                    // UTF-16BE，可能带 BOM（FE FF）
                    if (n >= 2 && payload[off] == 0xFE && payload[off + 1] == 0xFF)
                        return Clean(Encoding.BigEndianUnicode.GetString(payload, off + 2, n - 2));
                    return Clean(Encoding.BigEndianUnicode.GetString(payload, off, n));
                }
                // type 1 是 UTF-8，其余按 UTF-8 兜底
                return Clean(Encoding.UTF8.GetString(payload, off, n));
            }
            catch { return ""; }
        }

        // ---------------- 封面 ----------------
        public static byte[] ReadCover(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (ext == ".mp3") return ReadMp3Cover(fs);
                    if (ext == ".flac") return ReadFlacCover(fs);
                    if (ext == ".m4a") return ReadM4aCover(fs);
                }
            }
            catch { }
            return null;
        }

        private static byte[] ReadMp3Cover(Stream s)
        {
            try
            {
                if (s.Length < 10) return null;
                byte[] head = new byte[10];
                if (ReadFull(s, head, 0, 10) < 10) return null;
                if (head[0] != 'I' || head[1] != 'D' || head[2] != '3') return null;
                int ver = head[3];
                int flags = head[5];
                long size = ((long)head[6] << 21) | ((long)head[7] << 14) | ((long)head[8] << 7) | head[9];
                long start = 10;
                if ((flags & 0x10) != 0) size += 10;
                long end = start + size;
                if (end > s.Length || end < start) end = s.Length;
                s.Position = start;
                if ((flags & 0x40) != 0 && ver >= 3)
                {
                    byte[] eh = new byte[4];
                    if (ReadFull(s, eh, 0, 4) == 4)
                    {
                        long esz = (ver == 4)
                            ? ((long)(eh[0] & 0x7F) << 21) + ((long)(eh[1] & 0x7F) << 14) + ((long)(eh[2] & 0x7F) << 7) + (eh[3] & 0x7F)
                            : ((long)eh[0] << 24) | ((long)eh[1] << 16) | ((long)eh[2] << 8) | eh[3];
                        if (esz > 0 && esz < end - s.Position) s.Position += (ver == 4 ? esz - 4 : esz);
                    }
                }
                int hdrLen = ver == 2 ? 6 : 10;
                byte[] buf = new byte[10];
                while (s.Position + hdrLen <= end)
                {
                    if (ReadFull(s, buf, 0, hdrLen) < hdrLen) break;
                    string id;
                    long fsize;
                    if (ver == 2)
                    {
                        id = Encoding.ASCII.GetString(buf, 0, 3);
                        fsize = ((long)buf[3] << 16) | ((long)buf[4] << 8) | buf[5];
                    }
                    else
                    {
                        id = Encoding.ASCII.GetString(buf, 0, 4);
                        if (ver == 4)
                        {
                            long sync = ((long)(buf[4] & 0x7F) << 21) + ((long)(buf[5] & 0x7F) << 14) + ((long)(buf[6] & 0x7F) << 7) + (buf[7] & 0x7F);
                            fsize = (sync > 0 && s.Position + sync <= end) ? sync : ((long)buf[4] << 24) | ((long)buf[5] << 16) | ((long)buf[6] << 8) | buf[7];
                        }
                        else fsize = ((long)buf[4] << 24) | ((long)buf[5] << 16) | ((long)buf[6] << 8) | buf[7];
                    }
                    if (id.Length == 0 || id.Trim('\0').Length == 0) break;
                    if (fsize <= 0 || s.Position + fsize > end) break;

                    if (id == "APIC" || id == "PIC")
                    {
                        byte[] body = new byte[fsize];
                        int got = ReadFull(s, body, 0, (int)fsize);
                        return ExtractPicture(body, 0, got, id == "PIC");
                    }
                    s.Position += fsize;
                }
            }
            catch { }
            return null;
        }

        private static byte[] ExtractPicture(byte[] b, int off, int len, bool v22)
        {
            try
            {
                if (b == null || len < 4) return null;
                int end = off + len;
                int pos = off;
                int enc = b[pos++];
                if (v22)
                {
                    pos += 4;  // 3 字节图片格式 + 1 字节类型
                    int z = Array.IndexOf(b, (byte)0, pos, end - pos);
                    if (z < 0) return null;
                    pos = z + 1;
                }
                else
                {
                    int z = Array.IndexOf(b, (byte)0, pos, end - pos);  // MIME 结束
                    if (z < 0) return null;
                    pos = z + 1;
                    pos += 1;  // 图片类型
                    if (enc == 1 || enc == 2)
                    {
                        while (pos + 1 < end)
                        {
                            if (b[pos] == 0 && b[pos + 1] == 0) { pos += 2; break; }
                            pos += 2;
                        }
                    }
                    else
                    {
                        int z2 = Array.IndexOf(b, (byte)0, pos, end - pos);
                        if (z2 < 0) return null;
                        pos = z2 + 1;
                    }
                }
                if (pos >= end) return null;
                byte[] img = new byte[end - pos];
                Array.Copy(b, pos, img, 0, img.Length);
                return img;
            }
            catch { return null; }
        }

        private static byte[] ReadFlacCover(Stream s)
        {
            try
            {
                s.Position = 0;
                byte[] mark = new byte[4];
                if (ReadFull(s, mark, 0, 4) < 4) return null;
                if (mark[0] != 'f' || mark[1] != 'L' || mark[2] != 'a' || mark[3] != 'C') return null;
                byte[] hdr = new byte[4];
                while (s.Position + 4 <= s.Length)
                {
                    if (ReadFull(s, hdr, 0, 4) < 4) return null;
                    bool last = (hdr[0] & 0x80) != 0;
                    int type = hdr[0] & 0x7F;
                    int blen = (hdr[1] << 16) | (hdr[2] << 8) | hdr[3];
                    if (blen < 0 || s.Position + blen > s.Length) return null;
                    if (type == 6 && blen > 32)
                    {
                        byte[] b = new byte[blen];
                        if (ReadFull(s, b, 0, blen) < blen) return null;
                        int pos = 4;
                        if (pos + 4 > blen) return null;
                        int mimeLen = BE32(b, pos); pos += 4;
                        pos += mimeLen;
                        if (pos + 4 > blen) return null;
                        int descLen = BE32(b, pos); pos += 4;
                        pos += descLen;
                        pos += 16;
                        if (pos + 4 > blen) return null;
                        int dataLen = BE32(b, pos); pos += 4;
                        if (dataLen > 0 && pos + dataLen <= blen)
                        {
                            byte[] img = new byte[dataLen];
                            Array.Copy(b, pos, img, 0, dataLen);
                            return img;
                        }
                        return null;
                    }
                    s.Position += blen;
                    if (last) break;
                }
            }
            catch { }
            return null;
        }

        private static int BE32(byte[] b, int o)
        {
            return (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
        }

        private static byte[] ReadM4aCover(Stream s)
        {
            byte[] covr = FindM4aBox(s, 0, s.Length, "covr");
            if (covr == null || covr.Length < 16) return null;
            // covr 的 payload 是 data box：size(4)+"data"(4)+type(4)+locale(4)+图片
            int off = 8;
            if (covr[4] == 'd' && covr[5] == 'a' && covr[6] == 't' && covr[7] == 'a') off = 16;
            if (off >= covr.Length) return null;
            byte[] img = new byte[covr.Length - off];
            Array.Copy(covr, off, img, 0, img.Length);
            return img;
        }

        internal static byte[] FindM4aBox(Stream s, long start, long end, string target)
        {
            long pos = start;
            while (pos + 8 <= end)
            {
                s.Position = pos;
                byte[] h = new byte[8];
                if (ReadFull(s, h, 0, 8) < 8) break;
                long size = ((long)h[0] << 24) | ((long)h[1] << 16) | ((long)h[2] << 8) | h[3];
                string type = Latin1.GetString(h, 4, 4);
                long headerLen = 8;
                if (size == 1)
                {
                    byte[] l = new byte[8];
                    if (ReadFull(s, l, 0, 8) < 8) break;
                    size = ((long)l[0] << 56) | ((long)l[1] << 48) | ((long)l[2] << 40) | ((long)l[3] << 32) |
                           ((long)l[4] << 24) | ((long)l[5] << 16) | ((long)l[6] << 8) | l[7];
                    headerLen = 16;
                }
                else if (size == 0) size = end - pos;
                if (size < headerLen) break;
                long payloadStart = pos + headerLen;
                long payloadEnd = pos + size;
                if (payloadEnd > end) payloadEnd = end;
                if (type == target)
                {
                    s.Position = payloadStart;
                    byte[] data = new byte[payloadEnd - payloadStart];
                    int got = ReadFull(s, data, 0, data.Length);
                    byte[] r = new byte[got];
                    Array.Copy(data, r, got);
                    return r;
                }
                if (type == "moov" || type == "udta" || type == "meta" || type == "ilst")
                {
                    long childStart = payloadStart;
                    if (type == "meta") childStart += 4;
                    byte[] r = FindM4aBox(s, childStart, payloadEnd, target);
                    if (r != null) return r;
                }
                pos = payloadEnd;
            }
            return null;
        }
    }

    // ------------------------------------------------------------------
    // 拼音：内嵌 GB2312 一级字库（3755 字），运行时惰性解析成字典
    // 数据格式「字+全拼」，空格分隔；不读外部文件，不引第三方库
    // ------------------------------------------------------------------
    internal static class PinYin
    {
        private const string Data =
            "啊a 阿a 埃ai 挨ai 哎ai 唉ai 哀ai 皑ai 癌ai 蔼ai 矮ai 艾ai 碍ai 爱ai 隘ai 鞍an 氨an 安an 俺an 按an 暗an 岸an 胺an 案an " +
            "肮ang 昂ang 盎ang 凹ao 敖ao 熬ao 翱ao 袄ao 傲ao 奥ao 懊ao 澳ao 芭ba 捌ba 扒ba 叭ba 吧ba 笆ba 八ba 疤ba 巴ba 拔ba 跋ba 靶ba " +
            "把ba 耙ba 坝ba 霸ba 罢ba 爸ba 白bai 柏bai 百bai 摆bai 佰bai 败bai 拜bai 稗bai 斑ban 班ban 搬ban 扳ban 般ban 颁ban 板ban 版ban 扮ban 拌ban " +
            "伴ban 瓣ban 半ban 办ban 绊ban 邦bang 帮bang 梆bang 榜bang 膀bang 绑bang 棒bang 磅bang 蚌bang 镑bang 傍bang 谤bang 苞bao 胞bao 包bao 褒bao 剥bo 薄bao 雹bao " +
            "保bao 堡bao 饱bao 宝bao 抱bao 报bao 暴bao 豹bao 鲍bao 爆bao 杯bei 碑bei 悲bei 卑bei 北bei 辈bei 背bei 贝bei 钡bei 倍bei 狈bei 备bei 惫bei 焙bei " +
            "被bei 奔ben 苯ben 本ben 笨ben 崩beng 绷beng 甭beng 泵beng 蹦beng 迸beng 逼bi 鼻bi 比bi 鄙bi 笔bi 彼bi 碧bi 蓖bi 蔽bi 毕bi 毙bi 毖bi 币bi " +
            "庇bi 痹bi 闭bi 敝bi 弊bi 必bi 辟pi 壁bi 臂bi 避bi 陛bi 鞭bian 边bian 编bian 贬bian 扁bian 便bian 变bian 卞bian 辨bian 辩bian 辫bian 遍bian 标biao " +
            "彪biao 膘biao 表biao 鳖bie 憋bie 别bie 瘪bie 彬bin 斌bin 濒bin 滨bin 宾bin 摈bin 兵bing 冰bing 柄bing 丙bing 秉bing 饼bing 炳bing 病bing 并bing 玻bo 菠bo " +
            "播bo 拨bo 钵bo 波bo 博bo 勃bo 搏bo 铂bo 箔bo 伯bo 帛bo 舶bo 脖bo 膊bo 渤bo 泊po 驳bo 捕bu 卜bo 哺bu 补bu 埠bu 不bu 布bu " +
            "步bu 簿bu 部bu 怖bu 擦ca 猜cai 裁cai 材cai 才cai 财cai 睬cai 踩cai 采cai 彩cai 菜cai 蔡cai 餐can 参can 蚕can 残can 惭can 惨can 灿can 苍cang " +
            "舱cang 仓cang 沧cang 藏cang 操cao 糙cao 槽cao 曹cao 草cao 厕ce 策ce 侧ce 册ce 测ce 层ceng 蹭ceng 插cha 叉cha 茬cha 茶cha 查cha 碴cha 搽cha 察cha " +
            "岔cha 差cha 诧cha 拆chai 柴chai 豺chai 搀chan 掺can 蝉chan 馋chan 谗chan 缠chan 铲chan 产chan 阐chan 颤chan 昌chang 猖chang 场chang 尝chang 常chang 长zhang 偿chang 肠chang " +
            "厂chang 敞chang 畅chang 唱chang 倡chang 超chao 抄chao 钞chao 朝chao 嘲chao 潮chao 巢chao 吵chao 炒chao 车che 扯che 撤che 掣che 彻che 澈che 郴chen 臣chen 辰chen 尘chen " +
            "晨chen 忱chen 沉chen 陈chen 趁chen 衬chen 撑cheng 称cheng 城cheng 橙cheng 成cheng 呈cheng 乘cheng 程cheng 惩cheng 澄cheng 诚cheng 承cheng 逞cheng 骋cheng 秤cheng 吃chi 痴chi 持chi " +
            "匙shi 池chi 迟chi 弛chi 驰chi 耻chi 齿chi 侈chi 尺chi 赤chi 翅chi 斥chi 炽chi 充chong 冲chong 虫chong 崇chong 宠chong 抽chou 酬chou 畴chou 踌chou 稠chou 愁chou " +
            "筹chou 仇chou 绸chou 瞅chou 丑chou 臭chou 初chu 出chu 橱chu 厨chu 躇chu 锄chu 雏chu 滁chu 除chu 楚chu 础chu 储chu 矗chu 搐chu 触chu 处chu 揣chuai 川chuan " +
            "穿chuan 椽chuan 传chuan 船chuan 喘chuan 串chuan 疮chuang 窗chuang 幢chuang 床chuang 闯chuang 创chuang 吹chui 炊chui 捶chui 锤chui 垂chui 春chun 椿chun 醇chun 唇chun 淳chun 纯chun 蠢chun " +
            "戳chuo 绰chuo 疵ci 茨ci 磁ci 雌ci 辞ci 慈ci 瓷ci 词ci 此ci 刺ci 赐ci 次ci 聪cong 葱cong 囱cong 匆cong 从cong 丛cong 凑cou 粗cu 醋cu 簇cu " +
            "促cu 蹿cuan 篡cuan 窜cuan 摧cui 崔cui 催cui 脆cui 瘁cui 粹cui 淬cui 翠cui 村cun 存cun 寸cun 磋cuo 撮cuo 搓cuo 措cuo 挫cuo 错cuo 搭da 达da 答da " +
            "瘩da 打da 大da 呆dai 歹dai 傣dai 戴dai 带dai 殆dai 代dai 贷dai 袋dai 待dai 逮dai 怠dai 耽dan 担dan 丹dan 单dan 郸dan 掸dan 胆dan 旦dan 氮dan " +
            "但dan 惮dan 淡dan 诞dan 弹dan 蛋dan 当dang 挡dang 党dang 荡dang 档dang 刀dao 捣dao 蹈dao 倒dao 岛dao 祷dao 导dao 到dao 稻dao 悼dao 道dao 盗dao 德de " +
            "得de 的de 蹬deng 灯deng 登deng 等deng 瞪deng 凳deng 邓deng 堤di 低di 滴di 迪di 敌di 笛di 狄di 涤di 翟di 嫡di 抵di 底di 地di 蒂di 第di " +
            "帝di 弟di 递di 缔di 颠dian 掂dian 滇dian 碘dian 点dian 典dian 靛dian 垫dian 电dian 佃dian 甸dian 店dian 惦dian 奠dian 淀dian 殿dian 碉diao 叼diao 雕diao 凋diao " +
            "刁diao 掉diao 吊diao 钓diao 调diao 跌die 爹die 碟die 蝶die 迭die 谍die 叠die 丁ding 盯ding 叮ding 钉ding 顶ding 鼎ding 锭ding 定ding 订ding 丢diu 东dong 冬dong " +
            "董dong 懂dong 动dong 栋dong 侗dong 恫dong 冻dong 洞dong 兜dou 抖dou 斗dou 陡dou 豆dou 逗dou 痘dou 都dou 督du 毒du 犊du 独du 读du 堵du 睹du 赌du " +
            "杜du 镀du 肚du 度du 渡du 妒du 端duan 短duan 锻duan 段duan 断duan 缎duan 堆dui 兑dui 队dui 对dui 墩dun 吨dun 蹲dun 敦dun 顿dun 囤dun 钝dun 盾dun " +
            "遁dun 掇duo 哆duo 多duo 夺duo 垛duo 躲duo 朵duo 跺duo 舵duo 剁duo 惰duo 堕duo 蛾e 峨e 鹅e 俄e 额e 讹e 娥e 恶e 厄e 扼e 遏e " +
            "鄂e 饿e 恩en 而er 儿er 耳er 尔er 饵er 洱er 二er 贰er 发fa 罚fa 筏fa 伐fa 乏fa 阀fa 法fa 珐fa 藩fan 帆fan 番fan 翻fan 樊fan " +
            "矾fan 钒fan 繁fan 凡fan 烦fan 反fan 返fan 范fan 贩fan 犯fan 饭fan 泛fan 坊fang 芳fang 方fang 肪fang 房fang 防fang 妨fang 仿fang 访fang 纺fang 放fang 菲fei " +
            "非fei 啡fei 飞fei 肥fei 匪fei 诽fei 吠fei 肺fei 废fei 沸fei 费fei 芬fen 酚fen 吩fen 氛fen 分fen 纷fen 坟fen 焚fen 汾fen 粉fen 奋fen 份fen 忿fen " +
            "愤fen 粪fen 丰feng 封feng 枫feng 蜂feng 峰feng 锋feng 风feng 疯feng 烽feng 逢feng 冯feng 缝feng 讽feng 奉feng 凤feng 佛fu 否fou 夫fu 敷fu 肤fu 孵fu 扶fu " +
            "拂fu 辐fu 幅fu 氟fu 符fu 伏fu 俘fu 服fu 浮fu 涪fu 福fu 袱fu 弗fu 甫fu 抚fu 辅fu 俯fu 釜fu 斧fu 脯pu 腑fu 府fu 腐fu 赴fu " +
            "副fu 覆fu 赋fu 复fu 傅fu 付fu 阜fu 父fu 腹fu 负fu 富fu 讣fu 附fu 妇fu 缚fu 咐fu 噶ga 嘎ga 该gai 改gai 概gai 钙gai 盖gai 溉gai " +
            "干gan 甘gan 杆gan 柑gan 竿gan 肝gan 赶gan 感gan 秆gan 敢gan 赣gan 冈gang 刚gang 钢gang 缸gang 肛gang 纲gang 岗gang 港gang 杠gang 篙gao 皋gao 高gao 膏gao " +
            "羔gao 糕gao 搞gao 镐gao 稿gao 告gao 哥ge 歌ge 搁ge 戈ge 鸽ge 胳ge 疙ge 割ge 革ge 葛ge 格ge 蛤ha 阁ge 隔ge 铬ge 个ge 各ge 给gei " +
            "根gen 跟gen 耕geng 更geng 庚geng 羹geng 埂geng 耿geng 梗geng 工gong 攻gong 功gong 恭gong 龚gong 供gong 躬gong 公gong 宫gong 弓gong 巩gong 汞gong 拱gong 贡gong 共gong " +
            "钩gou 勾gou 沟gou 苟gou 狗gou 垢gou 构gou 购gou 够gou 辜gu 菇gu 咕gu 箍gu 估gu 沽gu 孤gu 姑gu 鼓gu 古gu 蛊gu 骨gu 谷gu 股gu 故gu " +
            "顾gu 固gu 雇gu 刮gua 瓜gua 剐gua 寡gua 挂gua 褂gua 乖guai 拐guai 怪guai 棺guan 关guan 官guan 冠guan 观guan 管guan 馆guan 罐guan 惯guan 灌guan 贯guan 光guang " +
            "广guang 逛guang 瑰gui 规gui 圭gui 硅gui 归gui 龟gui 闺gui 轨gui 鬼gui 诡gui 癸gui 桂gui 柜gui 跪gui 贵gui 刽gui 辊gun 滚gun 棍gun 锅guo 郭guo 国guo " +
            "果guo 裹guo 过guo 哈ha 骸hai 孩hai 海hai 氦hai 亥hai 害hai 骇hai 酣han 憨han 邯han 韩han 含han 涵han 寒han 函han 喊han 罕han 翰han 撼han 捍han " +
            "旱han 憾han 悍han 焊han 汗han 汉han 夯hang 杭hang 航hang 壕hao 嚎hao 豪hao 毫hao 郝hao 好hao 耗hao 号hao 浩hao 呵he 喝he 荷he 菏he 核he 禾he " +
            "和he 何he 合he 盒he 貉hao 阂he 河he 涸he 赫he 褐he 鹤he 贺he 嘿hei 黑hei 痕hen 很hen 狠hen 恨hen 哼heng 亨heng 横heng 衡heng 恒heng 轰hong " +
            "哄hong 烘hong 虹hong 鸿hong 洪hong 宏hong 弘hong 红hong 喉hou 侯hou 猴hou 吼hou 厚hou 候hou 后hou 呼hu 乎hu 忽hu 瑚hu 壶hu 葫hu 胡hu 蝴hu 狐hu " +
            "糊hu 湖hu 弧hu 虎hu 唬hu 护hu 互hu 沪hu 户hu 花hua 哗hua 华hua 猾hua 滑hua 画hua 划hua 化hua 话hua 槐huai 徊huai 怀huai 淮huai 坏huai 欢huan " +
            "环huan 桓huan 还hai 缓huan 换huan 患huan 唤huan 痪huan 豢huan 焕huan 涣huan 宦huan 幻huan 荒huang 慌huang 黄huang 磺huang 蝗huang 簧huang 皇huang 凰huang 惶huang 煌huang 晃huang " +
            "幌huang 恍huang 谎huang 灰hui 挥hui 辉hui 徽hui 恢hui 蛔hui 回hui 毁hui 悔hui 慧hui 卉hui 惠hui 晦hui 贿hui 秽hui 会hui 烩hui 汇hui 讳hui 诲hui 绘hui " +
            "荤hun 昏hun 婚hun 魂hun 浑hun 混hun 豁huo 活huo 伙huo 火huo 获huo 或huo 惑huo 霍huo 货huo 祸huo 击ji 圾ji 基ji 机ji 畸ji 稽ji 积ji 箕ji " +
            "肌ji 饥ji 迹ji 激ji 讥ji 鸡ji 姬ji 绩ji 缉ji 吉ji 极ji 棘ji 辑ji 籍ji 集ji 及ji 急ji 疾ji 汲ji 即ji 嫉ji 级ji 挤ji 几ji " +
            "脊ji 己ji 蓟ji 技ji 冀ji 季ji 伎ji 祭ji 剂ji 悸ji 济ji 寄ji 寂ji 计ji 记ji 既ji 忌ji 际ji 妓ji 继ji 纪ji 嘉jia 枷jia 夹jia " +
            "佳jia 家jia 加jia 荚jia 颊jia 贾jia 甲jia 钾jia 假jia 稼jia 价jia 架jia 驾jia 嫁jia 歼jian 监jian 坚jian 尖jian 笺jian 间jian 煎jian 兼jian 肩jian 艰jian " +
            "奸jian 缄jian 茧jian 检jian 柬jian 碱jian 硷jian 拣jian 捡jian 简jian 俭jian 剪jian 减jian 荐jian 槛kan 鉴jian 践jian 贱jian 见jian 键jian 箭jian 件jian 健jian 舰jian " +
            "剑jian 饯jian 渐jian 溅jian 涧jian 建jian 僵jiang 姜jiang 将jiang 浆jiang 江jiang 疆jiang 蒋jiang 桨jiang 奖jiang 讲jiang 匠jiang 酱jiang 降jiang 蕉jiao 椒jiao 礁jiao 焦jiao 胶jiao " +
            "交jiao 郊jiao 浇jiao 骄jiao 娇jiao 嚼jue 搅jiao 铰jiao 矫jiao 侥jiao 脚jiao 狡jiao 角jiao 饺jiao 缴jiao 绞jiao 剿jiao 教jiao 酵jiao 轿jiao 较jiao 叫jiao 窖jiao 揭jie " +
            "接jie 皆jie 秸jie 街jie 阶jie 截jie 劫jie 节jie 桔ju 杰jie 捷jie 睫jie 竭jie 洁jie 结jie 解jie 姐jie 戒jie 藉ji 芥jie 界jie 借jie 介jie 疥jie " +
            "诫jie 届jie 巾jin 筋jin 斤jin 金jin 今jin 津jin 襟jin 紧jin 锦jin 仅jin 谨jin 进jin 靳jin 晋jin 禁jin 近jin 烬jin 浸jin 尽jin 劲jin 荆jing 兢jing " +
            "茎jing 睛jing 晶jing 鲸jing 京jing 惊jing 精jing 粳jing 经jing 井jing 警jing 景jing 颈jing 静jing 境jing 敬jing 镜jing 径jing 痉jing 靖jing 竟jing 竞jing 净jing 炯jiong " +
            "窘jiong 揪jiu 究jiu 纠jiu 玖jiu 韭jiu 久jiu 灸jiu 九jiu 酒jiu 厩jiu 救jiu 旧jiu 臼jiu 舅jiu 咎jiu 就jiu 疚jiu 鞠ju 拘ju 狙ju 疽ju 居ju 驹ju " +
            "菊ju 局ju 咀ju 矩ju 举ju 沮ju 聚ju 拒ju 据ju 巨ju 具ju 距ju 踞ju 锯ju 俱ju 句ju 惧ju 炬ju 剧ju 捐juan 鹃juan 娟juan 倦juan 眷juan " +
            "卷juan 绢juan 撅jue 攫jue 抉jue 掘jue 倔jue 爵jue 觉jue 决jue 诀jue 绝jue 均jun 菌jun 钧jun 军jun 君jun 峻jun 俊jun 竣jun 浚jun 郡jun 骏jun 喀ka " +
            "咖ka 卡ka 咯ge 开kai 揩kai 楷kai 凯kai 慨kai 刊kan 堪kan 勘kan 坎kan 砍kan 看kan 康kang 慷kang 糠kang 扛kang 抗kang 亢kang 炕kang 考kao 拷kao 烤kao " +
            "靠kao 坷ke 苛ke 柯ke 棵ke 磕ke 颗ke 科ke 壳ke 咳ke 可ke 渴ke 克ke 刻ke 客ke 课ke 肯ken 啃ken 垦ken 恳ken 坑keng 吭keng 空kong 恐kong " +
            "孔kong 控kong 抠kou 口kou 扣kou 寇kou 枯ku 哭ku 窟ku 苦ku 酷ku 库ku 裤ku 夸kua 垮kua 挎kua 跨kua 胯kua 块kuai 筷kuai 侩kuai 快kuai 宽kuan 款kuan " +
            "匡kuang 筐kuang 狂kuang 框kuang 矿kuang 眶kuang 旷kuang 况kuang 亏kui 盔kui 岿kui 窥kui 葵kui 奎kui 魁kui 傀gui 馈kui 愧kui 溃kui 坤kun 昆kun 捆kun 困kun 括kuo " +
            "扩kuo 廓kuo 阔kuo 垃la 拉la 喇la 蜡la 腊la 辣la 啦la 莱lai 来lai 赖lai 蓝lan 婪lan 栏lan 拦lan 篮lan 阑lan 兰lan 澜lan 谰lan 揽lan 览lan " +
            "懒lan 缆lan 烂lan 滥lan 琅lang 榔lang 狼lang 廊lang 郎lang 朗lang 浪lang 捞lao 劳lao 牢lao 老lao 佬lao 姥lao 酪lao 烙lao 涝lao 勒lei 乐le 雷lei 镭lei " +
            "蕾lei 磊lei 累lei 儡lei 垒lei 擂lei 肋le 类lei 泪lei 棱leng 楞leng 冷leng 厘li 梨li 犁li 黎li 篱li 狸li 离li 漓li 理li 李li 里li 鲤li " +
            "礼li 莉li 荔li 吏li 栗li 丽li 厉li 励li 砾li 历li 利li 傈li 例li 俐li 痢li 立li 粒li 沥li 隶li 力li 璃li 哩li 俩lia 联lian " +
            "莲lian 连lian 镰lian 廉lian 怜lian 涟lian 帘lian 敛lian 脸lian 链lian 恋lian 炼lian 练lian 粮liang 凉liang 梁liang 粱liang 良liang 两liang 辆liang 量liang 晾liang 亮liang 谅liang " +
            "撩liao 聊liao 僚liao 疗liao 燎liao 寥liao 辽liao 潦lao 了le 撂liao 镣liao 廖liao 料liao 列lie 裂lie 烈lie 劣lie 猎lie 琳lin 林lin 磷lin 霖lin 临lin 邻lin " +
            "鳞lin 淋lin 凛lin 赁lin 吝lin 拎lin 玲ling 菱ling 零ling 龄ling 铃ling 伶ling 羚ling 凌ling 灵ling 陵ling 岭ling 领ling 另ling 令ling 溜liu 琉liu 榴liu 硫liu " +
            "馏liu 留liu 刘liu 瘤liu 流liu 柳liu 六liu 龙long 聋long 咙long 笼long 窿long 隆long 垄long 拢long 陇long 楼lou 娄lou 搂lou 篓lou 漏lou 陋lou 芦lu 卢lu " +
            "颅lu 庐lu 炉lu 掳lu 卤lu 虏lu 鲁lu 麓lu 碌lu 露lu 路lu 赂lu 鹿lu 潞lu 禄lu 录lu 陆lu 戮lu 驴lv 吕lv 铝lv 侣lv 旅lv 履lv " +
            "屡lv 缕lv 虑lv 氯lv 律lv 率lv 滤lv 绿lv 峦luan 挛luan 孪luan 滦luan 卵luan 乱luan 掠lve 略lve 抡lun 轮lun 伦lun 仑lun 沦lun 纶lun 论lun 萝luo " +
            "螺luo 罗luo 逻luo 锣luo 箩luo 骡luo 裸luo 落luo 洛luo 骆luo 络luo 妈ma 麻ma 玛ma 码ma 蚂ma 马ma 骂ma 嘛ma 吗ma 埋mai 买mai 麦mai 卖mai " +
            "迈mai 脉mai 瞒man 馒man 蛮man 满man 蔓man 曼man 慢man 漫man 谩man 芒mang 茫mang 盲mang 氓mang 忙mang 莽mang 猫mao 茅mao 锚mao 毛mao 矛mao 铆mao 卯mao " +
            "茂mao 冒mao 帽mao 貌mao 贸mao 么me 玫mei 枚mei 梅mei 酶mei 霉mei 煤mei 没mei 眉mei 媒mei 镁mei 每mei 美mei 昧mei 寐mei 妹mei 媚mei 门men 闷men " +
            "们men 萌meng 蒙meng 檬meng 盟meng 锰meng 猛meng 梦meng 孟meng 眯mi 醚mi 靡mi 糜mi 迷mi 谜mi 弥mi 米mi 秘mi 觅mi 泌mi 蜜mi 密mi 幂mi 棉mian " +
            "眠mian 绵mian 冕mian 免mian 勉mian 娩mian 缅mian 面mian 苗miao 描miao 瞄miao 藐miao 秒miao 渺miao 庙miao 妙miao 蔑mie 灭mie 民min 抿min 皿min 敏min 悯min 闽min " +
            "明ming 螟ming 鸣ming 铭ming 名ming 命ming 谬miu 摸mo 摹mo 蘑mo 模mo 膜mo 磨mo 摩mo 魔mo 抹mo 末mo 莫mo 墨mo 默mo 沫mo 漠mo 寞mo 陌mo " +
            "谋mou 牟mou 某mou 拇mu 牡mu 亩mu 姆mu 母mu 墓mu 暮mu 幕mu 募mu 慕mu 木mu 目mu 睦mu 牧mu 穆mu 拿na 哪na 呐na 钠na 那na 娜na " +
            "纳na 氖nai 乃nai 奶nai 耐nai 奈nai 南nan 男nan 难nan 囊nang 挠nao 脑nao 恼nao 闹nao 淖nao 呢ne 馁nei 内nei 嫩nen 能neng 妮ni 霓ni 倪ni 泥ni " +
            "尼ni 拟ni 你ni 匿ni 腻ni 逆ni 溺ni 蔫nian 拈nian 年nian 碾nian 撵nian 捻nian 念nian 娘niang 酿niang 鸟niao 尿niao 捏nie 聂nie 孽nie 啮nie 镊nie 镍nie " +
            "涅nie 您nin 柠ning 狞ning 凝ning 宁ning 拧ning 泞ning 牛niu 扭niu 钮niu 纽niu 脓nong 浓nong 农nong 弄nong 奴nu 努nu 怒nu 女nv 暖nuan 虐nve 疟nve 挪nuo " +
            "懦nuo 糯nuo 诺nuo 哦o 欧ou 鸥ou 殴ou 藕ou 呕ou 偶ou 沤ou 啪pa 趴pa 爬pa 帕pa 怕pa 琶pa 拍pai 排pai 牌pai 徘pai 湃pai 派pai 攀pan " +
            "潘pan 盘pan 磐pan 盼pan 畔pan 判pan 叛pan 乓pang 庞pang 旁pang 耪pang 胖pang 抛pao 咆pao 刨pao 炮pao 袍pao 跑pao 泡pao 呸pei 胚pei 培pei 裴pei 赔pei " +
            "陪pei 配pei 佩pei 沛pei 喷pen 盆pen 砰peng 抨peng 烹peng 澎peng 彭peng 蓬peng 棚peng 硼peng 篷peng 膨peng 朋peng 鹏peng 捧peng 碰peng 坯pi 砒pi 霹pi 批pi " +
            "披pi 劈pi 琵pi 毗pi 啤pi 脾pi 疲pi 皮pi 匹pi 痞pi 僻pi 屁pi 譬pi 篇pian 偏pian 片pian 骗pian 飘piao 漂piao 瓢piao 票piao 撇pie 瞥pie 拼pin " +
            "频pin 贫pin 品pin 聘pin 乒ping 坪ping 苹ping 萍ping 平ping 凭ping 瓶ping 评ping 屏ping 坡po 泼po 颇po 婆po 破po 魄po 迫po 粕po 剖pou 扑pu 铺pu " +
            "仆pu 莆pu 葡pu 菩pu 蒲pu 埔pu 朴pu 圃pu 普pu 浦pu 谱pu 曝pu 瀑pu 期qi 欺qi 栖qi 戚qi 妻qi 七qi 凄qi 漆qi 柒qi 沏qi 其qi " +
            "棋qi 奇qi 歧qi 畦qi 崎qi 脐qi 齐qi 旗qi 祈qi 祁qi 骑qi 起qi 岂qi 乞qi 企qi 启qi 契qi 砌qi 器qi 气qi 迄qi 弃qi 汽qi 泣qi " +
            "讫qi 掐qia 恰qia 洽qia 牵qian 扦qian 钎qian 铅qian 千qian 迁qian 签qian 仟qian 谦qian 乾qian 黔qian 钱qian 钳qian 前qian 潜qian 遣qian 浅qian 谴qian 堑qian 嵌qian " +
            "欠qian 歉qian 枪qiang 呛qiang 腔qiang 羌qiang 墙qiang 蔷qiang 强qiang 抢qiang 橇qiao 锹qiao 敲qiao 悄qiao 桥qiao 瞧qiao 乔qiao 侨qiao 巧qiao 鞘qiao 撬qiao 翘qiao 峭qiao 俏qiao " +
            "窍qiao 切qie 茄jia 且qie 怯qie 窃qie 钦qin 侵qin 亲qin 秦qin 琴qin 勤qin 芹qin 擒qin 禽qin 寝qin 沁qin 青qing 轻qing 氢qing 倾qing 卿qing 清qing 擎qing " +
            "晴qing 氰qing 情qing 顷qing 请qing 庆qing 琼qiong 穷qiong 秋qiu 丘qiu 邱qiu 球qiu 求qiu 囚qiu 酋qiu 泅qiu 趋qu 区qu 蛆qu 曲qu 躯qu 屈qu 驱qu 渠qu " +
            "取qu 娶qu 龋qu 趣qu 去qu 圈quan 颧quan 权quan 醛quan 泉quan 全quan 痊quan 拳quan 犬quan 券quan 劝quan 缺que 炔gui 瘸que 却que 鹊que 榷que 确que 雀que " +
            "裙qun 群qun 然ran 燃ran 冉ran 染ran 瓤rang 壤rang 攘rang 嚷rang 让rang 饶rao 扰rao 绕rao 惹re 热re 壬ren 仁ren 人ren 忍ren 韧ren 任ren 认ren 刃ren " +
            "妊ren 纫ren 扔reng 仍reng 日ri 戎rong 茸rong 蓉rong 荣rong 融rong 熔rong 溶rong 容rong 绒rong 冗rong 揉rou 柔rou 肉rou 茹ru 蠕ru 儒ru 孺ru 如ru 辱ru " +
            "乳ru 汝ru 入ru 褥ru 软ruan 阮ruan 蕊rui 瑞rui 锐rui 闰run 润run 若ruo 弱ruo 撒sa 洒sa 萨sa 腮sai 鳃sai 塞sai 赛sai 三san 叁san 伞san 散san " +
            "桑sang 嗓sang 丧sang 搔sao 骚sao 扫sao 嫂sao 瑟se 色se 涩se 森sen 僧seng 莎sha 砂sha 杀sha 刹sha 沙sha 纱sha 傻sha 啥sha 煞sha 筛shai 晒shai 珊shan " +
            "苫shan 杉shan 山shan 删shan 煽shan 衫shan 闪shan 陕shan 擅shan 赡shan 膳shan 善shan 汕shan 扇shan 缮shan 墒shang 伤shang 商shang 赏shang 晌shang 上shang 尚shang 裳shang 梢shao " +
            "捎shao 稍shao 烧shao 芍shao 勺shao 韶shao 少shao 哨shao 邵shao 绍shao 奢she 赊she 蛇she 舌she 舍she 赦she 摄she 射she 慑she 涉she 社she 设she 砷shen 申shen " +
            "呻shen 伸shen 身shen 深shen 娠shen 绅shen 神shen 沈shen 审shen 婶shen 甚shen 肾shen 慎shen 渗shen 声sheng 生sheng 甥sheng 牲sheng 升sheng 绳sheng 省sheng 盛sheng 剩sheng 胜sheng " +
            "圣sheng 师shi 失shi 狮shi 施shi 湿shi 诗shi 尸shi 虱shi 十shi 石shi 拾shi 时shi 什shen 食shi 蚀shi 实shi 识shi 史shi 矢shi 使shi 屎shi 驶shi 始shi " +
            "式shi 示shi 士shi 世shi 柿shi 事shi 拭shi 誓shi 逝shi 势shi 是shi 嗜shi 噬shi 适shi 仕shi 侍shi 释shi 饰shi 氏shi 市shi 恃shi 室shi 视shi 试shi " +
            "收shou 手shou 首shou 守shou 寿shou 授shou 售shou 受shou 瘦shou 兽shou 蔬shu 枢shu 梳shu 殊shu 抒shu 输shu 叔shu 舒shu 淑shu 疏shu 书shu 赎shu 孰shu 熟shu " +
            "薯shu 暑shu 曙shu 署shu 蜀shu 黍shu 鼠shu 属shu 术shu 述shu 树shu 束shu 戍shu 竖shu 墅shu 庶shu 数shu 漱shu 恕shu 刷shua 耍shua 摔shuai 衰shuai 甩shuai " +
            "帅shuai 栓shuan 拴shuan 霜shuang 双shuang 爽shuang 谁shui 水shui 睡shui 税shui 吮shun 瞬shun 顺shun 舜shun 说shuo 硕shuo 朔shuo 烁shuo 斯si 撕si 嘶si 思si 私si 司si " +
            "丝si 死si 肆si 寺si 嗣si 四si 伺ci 似shi 饲si 巳si 松song 耸song 怂song 颂song 送song 宋song 讼song 诵song 搜sou 艘sou 擞sou 嗽sou 苏su 酥su " +
            "俗su 素su 速su 粟su 僳su 塑su 溯su 宿su 诉su 肃su 酸suan 蒜suan 算suan 虽sui 隋sui 随sui 绥sui 髓sui 碎sui 岁sui 穗sui 遂sui 隧sui 祟sui " +
            "孙sun 损sun 笋sun 蓑suo 梭suo 唆suo 缩suo 琐suo 索suo 锁suo 所suo 塌ta 他ta 它ta 她ta 塔ta 獭ta 挞ta 蹋ta 踏ta 胎tai 苔tai 抬tai 台tai " +
            "泰tai 酞tai 太tai 态tai 汰tai 坍tan 摊tan 贪tan 瘫tan 滩tan 坛tan 檀tan 痰tan 潭tan 谭tan 谈tan 坦tan 毯tan 袒tan 碳tan 探tan 叹tan 炭tan 汤tang " +
            "塘tang 搪tang 堂tang 棠tang 膛tang 唐tang 糖tang 倘tang 躺tang 淌tang 趟tang 烫tang 掏tao 涛tao 滔tao 绦tao 萄tao 桃tao 逃tao 淘tao 陶tao 讨tao 套tao 特te " +
            "藤teng 腾teng 疼teng 誊teng 梯ti 剔ti 踢ti 锑ti 提ti 题ti 蹄ti 啼ti 体ti 替ti 嚏ti 惕ti 涕ti 剃ti 屉ti 天tian 添tian 填tian 田tian 甜tian " +
            "恬tian 舔tian 腆tian 挑tiao 条tiao 迢tiao 眺tiao 跳tiao 贴tie 铁tie 帖tie 厅ting 听ting 烃ting 汀ting 廷ting 停ting 亭ting 庭ting 挺ting 艇ting 通tong 桐tong 酮tong " +
            "瞳tong 同tong 铜tong 彤tong 童tong 桶tong 捅tong 筒tong 统tong 痛tong 偷tou 投tou 头tou 透tou 凸tu 秃tu 突tu 图tu 徒tu 途tu 涂tu 屠tu 土tu 吐tu " +
            "兔tu 湍tuan 团tuan 推tui 颓tui 腿tui 蜕tui 褪tui 退tui 吞tun 屯tun 臀tun 拖tuo 托tuo 脱tuo 鸵tuo 陀tuo 驮tuo 驼tuo 椭tuo 妥tuo 拓tuo 唾tuo 挖wa " +
            "哇wa 蛙wa 洼wa 娃wa 瓦wa 袜wa 歪wai 外wai 豌wan 弯wan 湾wan 玩wan 顽wan 丸wan 烷wan 完wan 碗wan 挽wan 晚wan 皖wan 惋wan 宛wan 婉wan 万wan " +
            "腕wan 汪wang 王wang 亡wang 枉wang 网wang 往wang 旺wang 望wang 忘wang 妄wang 威wei 巍wei 微wei 危wei 韦wei 违wei 桅wei 围wei 唯wei 惟wei 为wei 潍wei 维wei " +
            "苇wei 萎wei 委wei 伟wei 伪wei 尾wei 纬wei 未wei 蔚wei 味wei 畏wei 胃wei 喂wei 魏wei 位wei 渭wei 谓wei 尉wei 慰wei 卫wei 瘟wen 温wen 蚊wen 文wen " +
            "闻wen 纹wen 吻wen 稳wen 紊wen 问wen 嗡weng 翁weng 瓮weng 挝wo 蜗wo 涡wo 窝wo 我wo 斡wo 卧wo 握wo 沃wo 巫wu 呜wu 钨wu 乌wu 污wu 诬wu " +
            "屋wu 无wu 芜wu 梧wu 吾wu 吴wu 毋wu 武wu 五wu 捂wu 午wu 舞wu 伍wu 侮wu 坞wu 戊wu 雾wu 晤wu 物wu 勿wu 务wu 悟wu 误wu 昔xi " +
            "熙xi 析xi 西xi 硒xi 矽xi 晰xi 嘻xi 吸xi 锡xi 牺xi 稀xi 息xi 希xi 悉xi 膝xi 夕xi 惜xi 熄xi 烯xi 溪xi 汐xi 犀xi 檄xi 袭xi " +
            "席xi 习xi 媳xi 喜xi 铣xi 洗xi 系xi 隙xi 戏xi 细xi 瞎xia 虾xia 匣xia 霞xia 辖xia 暇xia 峡xia 侠xia 狭xia 下xia 厦sha 夏xia 吓xia 掀xian " +
            "锨xian 先xian 仙xian 鲜xian 纤xian 咸xian 贤xian 衔xian 舷xian 闲xian 涎xian 弦xian 嫌xian 显xian 险xian 现xian 献xian 县xian 腺xian 馅xian 羡xian 宪xian 陷xian 限xian " +
            "线xian 相xiang 厢xiang 镶xiang 香xiang 箱xiang 襄xiang 湘xiang 乡xiang 翔xiang 祥xiang 详xiang 想xiang 响xiang 享xiang 项xiang 巷xiang 橡xiang 像xiang 向xiang 象xiang 萧xiao 硝xiao 霄xiao " +
            "削xue 哮xiao 嚣xiao 销xiao 消xiao 宵xiao 淆xiao 晓xiao 小xiao 孝xiao 校xiao 肖xiao 啸xiao 笑xiao 效xiao 楔xie 些xie 歇xie 蝎xie 鞋xie 协xie 挟xie 携xie 邪xie " +
            "斜xie 胁xie 谐xie 写xie 械xie 卸xie 蟹xie 懈xie 泄xie 泻xie 谢xie 屑xie 薪xin 芯xin 锌xin 欣xin 辛xin 新xin 忻xin 心xin 信xin 衅xin 星xing 腥xing " +
            "猩xing 惺xing 兴xing 刑xing 型xing 形xing 邢xing 行xing 醒xing 幸xing 杏xing 性xing 姓xing 兄xiong 凶xiong 胸xiong 匈xiong 汹xiong 雄xiong 熊xiong 休xiu 修xiu 羞xiu 朽xiu " +
            "嗅xiu 锈xiu 秀xiu 袖xiu 绣xiu 墟xu 戌xu 需xu 虚xu 嘘xu 须xu 徐xu 许xu 蓄xu 酗xu 叙xu 旭xu 序xu 畜chu 恤xu 絮xu 婿xu 绪xu 续xu " +
            "轩xuan 喧xuan 宣xuan 悬xuan 旋xuan 玄xuan 选xuan 癣xuan 眩xuan 绚xuan 靴xue 薛xue 学xue 穴xue 雪xue 血xue 勋xun 熏xun 循xun 旬xun 询xun 寻xun 驯xun 巡xun " +
            "殉xun 汛xun 训xun 讯xun 逊xun 迅xun 压ya 押ya 鸦ya 鸭ya 呀ya 丫ya 芽ya 牙ya 蚜ya 崖ya 衙ya 涯ya 雅ya 哑ya 亚ya 讶ya 焉yan 咽yan " +
            "阉yan 烟yan 淹yan 盐yan 严yan 研yan 蜒yan 岩yan 延yan 言yan 颜yan 阎yan 炎yan 沿yan 奄yan 掩yan 眼yan 衍yan 演yan 艳yan 堰yan 燕yan 厌yan 砚yan " +
            "雁yan 唁yan 彦yan 焰yan 宴yan 谚yan 验yan 殃yang 央yang 鸯yang 秧yang 杨yang 扬yang 佯yang 疡yang 羊yang 洋yang 阳yang 氧yang 仰yang 痒yang 养yang 样yang 漾yang " +
            "邀yao 腰yao 妖yao 瑶yao 摇yao 尧yao 遥yao 窑yao 谣yao 姚yao 咬yao 舀yao 药yao 要yao 耀yao 椰ye 噎ye 耶ye 爷ye 野ye 冶ye 也ye 页ye 掖ye " +
            "业ye 叶ye 曳ye 腋ye 夜ye 液ye 一yi 壹yi 医yi 揖yi 铱yi 依yi 伊yi 衣yi 颐yi 夷yi 遗yi 移yi 仪yi 胰yi 疑yi 沂yi 宜yi 姨yi " +
            "彝yi 椅yi 蚁yi 倚yi 已yi 乙yi 矣yi 以yi 艺yi 抑yi 易yi 邑yi 屹yi 亿yi 役yi 臆yi 逸yi 肄yi 疫yi 亦yi 裔yi 意yi 毅yi 忆yi " +
            "义yi 益yi 溢yi 诣yi 议yi 谊yi 译yi 异yi 翼yi 翌yi 绎yi 茵yin 荫yin 因yin 殷yin 音yin 阴yin 姻yin 吟yin 银yin 淫yin 寅yin 饮yin 尹yin " +
            "引yin 隐yin 印yin 英ying 樱ying 婴ying 鹰ying 应ying 缨ying 莹ying 萤ying 营ying 荧ying 蝇ying 迎ying 赢ying 盈ying 影ying 颖ying 硬ying 映ying 哟yo 拥yong 佣yong " +
            "臃yong 痈yong 庸yong 雍yong 踊yong 蛹yong 咏yong 泳yong 涌yong 永yong 恿yong 勇yong 用yong 幽you 优you 悠you 忧you 尤you 由you 邮you 铀you 犹you 油you 游you " +
            "酉you 有you 友you 右you 佑you 釉you 诱you 又you 幼you 迂yu 淤yu 于yu 盂yu 榆yu 虞yu 愚yu 舆yu 余yu 俞yu 逾yu 鱼yu 愉yu 渝yu 渔yu " +
            "隅yu 予yu 娱yu 雨yu 与yu 屿yu 禹yu 宇yu 语yu 羽yu 玉yu 域yu 芋yu 郁yu 吁xu 遇yu 喻yu 峪yu 御yu 愈yu 欲yu 狱yu 育yu 誉yu " +
            "浴yu 寓yu 裕yu 预yu 豫yu 驭yu 鸳yuan 渊yuan 冤yuan 元yuan 垣yuan 袁yuan 原yuan 援yuan 辕yuan 园yuan 员yuan 圆yuan 猿yuan 源yuan 缘yuan 远yuan 苑yuan 愿yuan " +
            "怨yuan 院yuan 曰yue 约yue 越yue 跃yue 钥yao 岳yue 粤yue 月yue 悦yue 阅yue 耘yun 云yun 郧yun 匀yun 陨yun 允yun 运yun 蕴yun 酝yun 晕yun 韵yun 孕yun " +
            "匝za 砸za 杂za 栽zai 哉zai 灾zai 宰zai 载zai 再zai 在zai 咱zan 攒zan 暂zan 赞zan 赃zang 脏zang 葬zang 遭zao 糟zao 凿zao 藻zao 枣zao 早zao 澡zao " +
            "蚤zao 躁zao 噪zao 造zao 皂zao 灶zao 燥zao 责ze 择ze 则ze 泽ze 贼zei 怎zen 增zeng 憎zeng 曾ceng 赠zeng 扎zha 喳zha 渣zha 札zha 轧ya 铡zha 闸zha " +
            "眨zha 栅zha 榨zha 咋za 乍zha 炸zha 诈zha 摘zhai 斋zhai 宅zhai 窄zhai 债zhai 寨zhai 瞻zhan 毡zhan 詹zhan 粘zhan 沾zhan 盏zhan 斩zhan 辗nian 崭zhan 展zhan 蘸zhan " +
            "栈zhan 占zhan 战zhan 站zhan 湛zhan 绽zhan 樟zhang 章zhang 彰zhang 漳zhang 张zhang 掌zhang 涨zhang 杖zhang 丈zhang 帐zhang 账zhang 仗zhang 胀zhang 瘴zhang 障zhang 招zhao 昭zhao 找zhao " +
            "沼zhao 赵zhao 照zhao 罩zhao 兆zhao 肇zhao 召zhao 遮zhe 折zhe 哲zhe 蛰zhe 辙zhe 者zhe 锗zhe 蔗zhe 这zhe 浙zhe 珍zhen 斟zhen 真zhen 甄zhen 砧zhen 臻zhen 贞zhen " +
            "针zhen 侦zhen 枕zhen 疹zhen 诊zhen 震zhen 振zhen 镇zhen 阵zhen 蒸zheng 挣zheng 睁zheng 征zheng 狰zheng 争zheng 怔zheng 整zheng 拯zheng 正zheng 政zheng 帧zhen 症zheng 郑zheng 证zheng " +
            "芝zhi 枝zhi 支zhi 吱zhi 蜘zhi 知zhi 肢zhi 脂zhi 汁zhi 之zhi 织zhi 职zhi 直zhi 植zhi 殖zhi 执zhi 值zhi 侄zhi 址zhi 指zhi 止zhi 趾zhi 只zhi 旨zhi " +
            "纸zhi 志zhi 挚zhi 掷zhi 至zhi 致zhi 置zhi 帜zhi 峙zhi 制zhi 智zhi 秩zhi 稚zhi 质zhi 炙zhi 痔zhi 滞zhi 治zhi 窒zhi 中zhong 盅zhong 忠zhong 钟zhong 衷zhong " +
            "终zhong 种zhong 肿zhong 重zhong 仲zhong 众zhong 舟zhou 周zhou 州zhou 洲zhou 诌zhou 粥zhou 轴zhou 肘zhou 帚zhou 咒zhou 皱zhou 宙zhou 昼zhou 骤zhou 珠zhu 株zhu 蛛zhu 朱zhu " +
            "猪zhu 诸zhu 诛zhu 逐zhu 竹zhu 烛zhu 煮zhu 拄zhu 瞩zhu 嘱zhu 主zhu 著zhu 柱zhu 助zhu 蛀zhu 贮zhu 铸zhu 筑zhu 住zhu 注zhu 祝zhu 驻zhu 抓zhua 爪zhao " +
            "拽zhuai 专zhuan 砖zhuan 转zhuan 撰zhuan 赚zhuan 篆zhuan 桩zhuang 庄zhuang 装zhuang 妆zhuang 撞zhuang 壮zhuang 状zhuang 椎chui 锥zhui 追zhui 赘zhui 坠zhui 缀zhui 谆zhun 准zhun 捉zhuo 拙zhuo " +
            "卓zhuo 桌zhuo 琢zuo 茁zhuo 酌zhuo 啄zhuo 着zhe 灼zhuo 浊zhuo 兹zi 咨zi 资zi 姿zi 滋zi 淄zi 孜zi 紫zi 仔zai 籽zi 滓zi 子zi 自zi 渍zi 字zi " +
            "鬃zong 棕zong 踪zong 宗zong 综zong 总zong 纵zong 邹zou 走zou 奏zou 揍zou 租zu 足zu 卒zu 族zu 祖zu 诅zu 阻zu 组zu 钻zuan 纂zuan 嘴zui 醉zui 最zui " +
            "罪zui 尊zun 遵zun 昨zuo 左zuo 佐zuo 柞zha 做zuo 作zuo 坐zuo 座zuo ";

        private static Dictionary<char, string> map;

        // 原文 → 全拼 / 首字母，算过一次就留着（列表重建、A-Z 索引都会回头查同一批标题）
        private static readonly Dictionary<string, string> fullCache = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> initCache = new Dictionary<string, string>(StringComparer.Ordinal);

        private static Dictionary<char, string> Map
        {
            get
            {
                if (map != null) return map;
                Dictionary<char, string> d = new Dictionary<char, string>(4096);
                try
                {
                    string[] parts = Data.Split(' ');
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string p = parts[i];
                        if (p.Length < 2) continue;
                        char c = p[0];
                        if (d.ContainsKey(c)) continue;      // 多音字只留第一个（最常用那个）
                        d[c] = p.Substring(1);
                    }
                }
                catch
                {
                    d.Clear();                               // 表坏了就当没有，退回原文匹配，不抛
                }
                map = d;
                return map;
            }
        }

        public static string Full(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string hit;
            if (fullCache.TryGetValue(s, out hit)) return hit;
            Dictionary<char, string> m = Map;
            StringBuilder sb = new StringBuilder(s.Length * 3);
            for (int i = 0; i < s.Length; i++)
            {
                string py;
                if (m.Count > 0 && m.TryGetValue(s[i], out py)) sb.Append(py);
                else sb.Append(char.ToLowerInvariant(s[i]));
            }
            string r = sb.ToString();
            if (fullCache.Count > 20000) fullCache.Clear();
            fullCache[s] = r;
            return r;
        }

        public static string Initials(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string hit;
            if (initCache.TryGetValue(s, out hit)) return hit;
            Dictionary<char, string> m = Map;
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                string py;
                if (m.Count > 0 && m.TryGetValue(s[i], out py) && py.Length > 0) sb.Append(py[0]);
                else sb.Append(char.ToLowerInvariant(s[i]));
            }
            string r = sb.ToString();
            if (initCache.Count > 20000) initCache.Clear();
            initCache[s] = r;
            return r;
        }

        // A-Z 索引用：首字母大写；英文直接大写；认不出的一律归 '#'
        public static char IndexLetter(string s)
        {
            if (string.IsNullOrEmpty(s)) return '#';
            string t = s.TrimStart();
            if (t.Length == 0) return '#';
            char c = t[0];
            if (c >= 'a' && c <= 'z') return (char)(c - 32);
            if (c >= 'A' && c <= 'Z') return c;
            string py;
            if (Map.TryGetValue(c, out py) && py.Length > 0) return char.ToUpperInvariant(py[0]);
            return '#';
        }
    }

    // ------------------------------------------------------------------
    // 歌词
    // ------------------------------------------------------------------
    internal class Lyric
    {
        public TimeSpan Time;
        public string Text;
    }

    // ------------------------------------------------------------------
    // 繁转简（只给歌词面板第二条用，列表里的标题/歌手不动）
    // 数据来自 OpenCC 的 TSPhrases.txt / TSCharacters.txt（Apache-2.0）
    // 词组表在前、单字表在后；转换时先找最长词组，再逐字查单字表
    // ------------------------------------------------------------------
    internal static class T2S
    {
        // OpenCC TSPhrases.txt：357 条（只留长度 >= 2 的词组）
        private const string PhraseData =
            "大目乾連冥間救母變文\t大目乾连冥间救母变文\n衹見樹木不見森林\t只见树木不见森林\n書中自有千鍾粟\t书中自有千锺粟\n酒逢知己千鍾少\t酒逢知己千锺少\n旋轉乾坤之力\t旋转乾坤之力\n藉寇兵齎盜糧\t借寇兵赍盗粮\n一目瞭然\t一目了然\n不可貲計\t不可赀计\n乾乾淨淨\t干干净净\n乾乾脆脆\t干干脆脆\n乾化年間\t乾化年间\n乾坤一擲\t乾坤一掷\n" +
            "乾隆年間\t乾隆年间\n以免藉口\t以免借口\n以功覆過\t以功覆过\n任筆沈詩\t任笔沈诗\n侔德覆載\t侔德覆载\n傷亡枕藉\t伤亡枕藉\n其陰多蒐\t其阴多蒐\n出醜狼藉\t出丑狼藉\n反反覆覆\t反反复复\n反覆思維\t反复思维\n反覆思量\t反复思量\n名覆金甌\t名复金瓯\n" +
            "壺裏乾坤\t壶里乾坤\n幺麼小丑\t幺麽小丑\n幺麼小醜\t幺麽小丑\n後梁乾化\t后梁乾化\n情有獨鍾\t情有独钟\n意志消沈\t意志消沉\n所費不貲\t所费不赀\n扭轉乾坤\t扭转乾坤\n折戟沈沙\t折戟沉沙\n折戟沈河\t折戟沉河\n拉鍊工程\t拉链工程\n文錦覆阱\t文锦覆阱\n" +
            "旋乾轉坤\t旋乾转坤\n旋轉乾坤\t旋转乾坤\n死氣沈沈\t死气沉沉\n沈不住氣\t沉不住气\n沈得住氣\t沉得住气\n沈思往事\t沉思往事\n沈沒成本\t沉没成本\n沈湎酒色\t沉湎酒色\n沈澱出來\t沉淀出来\n沈睡不醒\t沉睡不醒\n沈詩任筆\t沈诗任笔\n沈迷不醒\t沉迷不醒\n" +
            "沈靜下來\t沉静下来\n沈魚落雁\t沉鱼落雁\n沈默不語\t沉默不语\n沈默寡言\t沉默寡言\n浪蕩乾坤\t浪荡乾坤\n深沈不露\t深沉不露\n狐藉虎威\t狐借虎威\n珍珠項鍊\t珍珠项链\n瞭如指掌\t了如指掌\n瞭然於心\t了然于心\n瞭若指掌\t了若指掌\n破釜沈舟\t破釜沉舟\n" +
            "簡單明瞭\t简单明了\n老態龍鍾\t老态龙钟\n肘手鍊足\t肘手链足\n落雁沈魚\t落雁沉鱼\n藉故推辭\t借故推辞\n藉此機會\t借此机会\n藉端生事\t借端生事\n藉箸代籌\t借箸代筹\n藉草枕塊\t借草枕块\n衹見樹木\t只见树木\n袖裏乾坤\t袖里乾坤\n覆蕉尋鹿\t覆蕉寻鹿\n" +
            "覆鹿尋蕉\t覆鹿寻蕉\n覆鹿遺蕉\t覆鹿遗蕉\n變徵之聲\t变徵之声\n變徵之音\t变徵之音\n買臣覆水\t买臣覆水\n踅門瞭戶\t踅门了户\n載沈載浮\t载沉载浮\n載浮載沈\t载浮载沉\n鑽石項鍊\t钻石项链\n陰陰沈沈\t阴阴沉沉\n雁杳魚沈\t雁杳鱼沉\n雖覆能復\t虽覆能复\n" +
            "顛乾倒坤\t颠乾倒坤\n顛倒乾坤\t颠倒乾坤\n魚沈雁杳\t鱼沉雁杳\n不瞭解\t不了解\n九逕山\t九迳山\n乾佑縣\t乾佑县\n乾安縣\t乾安县\n乾安鎮\t乾安镇\n乾斷食\t干断食\n乾清宮\t乾清宫\n乾闥婆\t乾闼婆\n二噁英\t二𫫇英\n" +
            "千鍾粟\t千锺粟\n反覆性\t反复性\n吳育昇\t吴育昇\n墨沈沈\t墨沉沉\n張法乾\t张法乾\n憑藉着\t凭借着\n找藉口\t找借口\n據瞭解\t据了解\n於梨華\t於梨华\n暗沈沈\t暗沉沉\n李昇勳\t李昇勋\n李澤鉅\t李泽钜\n" +
            "李鍊福\t李链福\n李鍾郁\t李锺郁\n梁章鉅\t梁章钜\n楊甦棣\t杨甦棣\n楊聯陞\t杨联陞\n氾勝之\t氾胜之\n沈住氣\t沉住气\n沈浸於\t沉浸于\n沈滯性\t沉滞性\n沈澱劑\t沉淀剂\n沈澱法\t沉淀法\n沈澱物\t沉淀物\n" +
            "沈甸甸\t沉甸甸\n沈砂池\t沉砂池\n沈積岩\t沉积岩\n沈積石\t沉积石\n溫昇豪\t温昇豪\n烏沈沈\t乌沉沉\n王彥昇\t王彦昇\n申昇勳\t申昇勋\n盧象昇\t卢象昇\n瞭解到\t了解到\n蒐于紅\t蒐于红\n蒐於紅\t蒐于红\n" +
            "藉助於\t借助于\n藉寇兵\t借寇兵\n覆醬瓿\t覆酱瓿\n許甦魂\t许甦魂\n貂覆額\t貂覆额\n赤石逕\t赤石迳\n錢鍾書\t钱锺书\n鍾萬梅\t锺万梅\n鍾重發\t锺重发\n閻鶴昇\t阎鹤昇\n陰沈沈\t阴沉沉\n陳志昇\t陈志昇\n" +
            "韓昇延\t韩昇延\n麪坏兒\t面坯儿\n麼些族\t麽些族\n黃鍾公\t黄锺公\n黑沈沈\t黑沉沉\n一坏\t一坯\n七逕\t七迳\n上逕\t上迳\n上鍊\t上链\n么麼\t幺麽\n么麽\t幺麽\n乾圖\t乾图\n" +
            "乾寧\t乾宁\n乾斷\t乾断\n乾紅\t干红\n乾統\t乾统\n乾綱\t乾纲\n乾縣\t乾县\n乾興\t乾兴\n仇讎\t仇雠\n傢俱\t家具\n凌藉\t凌借\n函覆\t函复\n南逕\t南迳\n" +
            "反覆\t反复\n吳祕\t吴祕\n回覆\t回复\n土坏\t土坯\n坏土\t坯土\n坏子\t坯子\n坏布\t坯布\n坏戶\t坯户\n夥頤\t夥颐\n幺麼\t幺麽\n張昇\t张昇\n彷彿\t仿佛\n" +
            "復甦\t复苏\n徵絃\t徵弦\n徵聲\t徵声\n徵調\t徵调\n憑藉\t凭借\n懷釐\t怀釐\n手鍊\t手链\n打坏\t打坯\n批覆\t批复\n拉坏\t拉坯\n拉鍊\t拉链\n拜覆\t拜复\n" +
            "捏坏\t捏坯\n擊沈\t击沉\n於倫\t於伦\n於則\t於则\n於單\t於单\n於戲\t於戏\n於潛\t於潜\n明瞭\t明了\n明覆\t明复\n昏沈\t昏沉\n東氾\t东氾\n校讎\t校雠\n" +
            "毛坏\t毛坯\n水逕\t水迳\n氾國\t氾国\n沈下\t沉下\n沈冤\t沉冤\n沈厚\t沉厚\n沈吟\t沉吟\n沈寂\t沉寂\n沈思\t沉思\n沈悶\t沉闷\n沈沒\t沉没\n沈浮\t沉浮\n" +
            "沈浸\t沉浸\n沈淪\t沉沦\n沈湎\t沉湎\n沈溺\t沉溺\n沈滯\t沉滞\n沈澱\t沉淀\n沈濁\t沉浊\n沈痛\t沉痛\n沈痼\t沉痼\n沈痾\t沉疴\n沈睡\t沉睡\n沈積\t沉积\n" +
            "沈筒\t沉筒\n沈船\t沉船\n沈落\t沉落\n沈迷\t沉迷\n沈醉\t沉醉\n沈重\t沉重\n沈降\t沉降\n沈陷\t沉陷\n沈靜\t沉静\n沈香\t沉香\n沈鬱\t沉郁\n沈默\t沉默\n" +
            "沙逕\t沙迳\n河逕\t河迳\n浮沈\t浮沉\n海哩\t海里\n深沈\t深沉\n滑藉\t滑借\n烏昇\t乌昇\n烏逕\t乌迳\n無序\t无序\n甚鉅\t甚钜\n甦生\t苏生\n甦醒\t苏醒\n" +
            "申覆\t申复\n畢昇\t毕昇\n發覆\t发覆\n瞭如\t了如\n瞭然\t了然\n瞭解\t了解\n磚坏\t砖坯\n示覆\t示复\n社逕\t社迳\n祕瓊\t祕琼\n稟覆\t禀复\n答覆\t答复\n" +
            "篤麼\t笃麽\n籌畫\t筹划\n素藉\t素借\n耳沈\t耳沉\n脫坏\t脱坯\n英哩\t英里\n茵藉\t茵借\n萬鍾\t万锺\n蒐獮\t蒐狝\n蒐獵\t蒐猎\n蔣昇\t蒋昇\n蕓薹\t芸薹\n" +
            "蕩覆\t荡覆\n蕭乾\t萧乾\n藉代\t借代\n藉以\t借以\n藉助\t借助\n藉卉\t借卉\n藉口\t借口\n藉喻\t借喻\n藉手\t借手\n藉據\t借据\n藉故\t借故\n藉方\t借方\n" +
            "藉條\t借条\n藉槁\t借槁\n藉機\t借机\n藉此\t借此\n藉甚\t借甚\n藉由\t借由\n藉着\t借着\n藉端\t借端\n藉詞\t借词\n藉讀\t借读\n藉資\t借资\n衹得\t只得\n" +
            "製坏\t制坯\n覆信\t复信\n覆呈\t复呈\n覆命\t复命\n覆墓\t复墓\n覆帳\t复帐\n覆幬\t覆帱\n覆按\t复按\n覆文\t复文\n覆校\t复校\n覆盤\t覆盘\n覆電\t复电\n" +
            "見覆\t见复\n計畫\t计划\n變徵\t变徵\n讎定\t雠定\n躪藉\t躏借\n逕口\t迳口\n逕聯\t迳联\n逕頭\t迳头\n醞藉\t酝借\n重覆\t重复\n金鍊\t金链\n鈞覆\t钧复\n" +
            "鉅子\t钜子\n鉅萬\t钜万\n鉅防\t钜防\n鉸鍊\t铰链\n銀鍊\t银链\n鋼坏\t钢坯\n鍊墜\t链坠\n鍊子\t链子\n鍊形\t链形\n鍊條\t链条\n鍊錘\t链锤\n鍊鎖\t链锁\n" +
            "鍛鍾\t锻锺\n鍾繇\t锺繇\n鍾鍛\t锺锻\n鍾馗\t锺馗\n鎖鍊\t锁链\n鐵鍊\t铁链\n鑿坏\t凿坯\n陰沈\t阴沉\n陳昇\t陈昇\n陳甦\t陈甦\n陶坏\t陶坯\n電覆\t电复\n" +
            "韓甦\t韩甦\n項鍊\t项链\n頗覆\t颇覆\n頸鍊\t颈链\n顧藉\t顾借\n馮甦\t冯甦\n黃甦\t黄甦\n龍鍾\t龙钟\n龔昇\t龚昇\n";

        // OpenCC TSCharacters.txt：3221 条（已去掉繁简相同的空转项）
        private const string CharData =
            "㑯\t㑔\n㑳\t㑇\n㑶\t㐹\n㓨\t刾\n㗲\t𠵾\n㘚\t㘎\n㜄\t㚯\n㜏\t㛣\n㜢\t𡞱\n㠏\t㟆\n㠣\t𫵷\n㥮\t㤘\n" +
            "㩜\t㨫\n㩳\t㧐\n㩵\t擜\n㺏\t𤠋\n䁪\t𥇢\n䁻\t䀥\n䃮\t鿎\n䊷\t䌶\n䋙\t䌺\n䋚\t䌻\n䋹\t䌿\n䋻\t䌾\n" +
            "䍦\t䍠\n䎱\t䎬\n䓣\t𬜯\n䙡\t䙌\n䜀\t䜧\n䝼\t䞍\n䡵\t𫟦\n䥇\t䦂\n䥑\t鿏\n䥕\t𬭯\n䥱\t䥾\n䦛\t䦶\n" +
            "䦟\t䦷\n䧢\t𨸟\n䮄\t𫠊\n䯀\t䯅\n䰾\t鲃\n䱷\t䲣\n䱽\t䲝\n䲁\t鳚\n䲘\t鳤\n䴉\t鹮\n丟\t丢\n並\t并\n" +
            "乾\t干\n亂\t乱\n亙\t亘\n亞\t亚\n佇\t伫\n佈\t布\n佔\t占\n併\t并\n來\t来\n侖\t仑\n侶\t侣\n侷\t局\n" +
            "俁\t俣\n係\t系\n俔\t伣\n俠\t侠\n俥\t伡\n俬\t私\n倀\t伥\n倆\t俩\n倈\t俫\n倉\t仓\n個\t个\n們\t们\n" +
            "倖\t幸\n倫\t伦\n倲\t㑈\n偉\t伟\n偑\t㐽\n側\t侧\n偵\t侦\n偽\t伪\n傌\t㐷\n傑\t杰\n傖\t伧\n傘\t伞\n" +
            "備\t备\n傢\t家\n傭\t佣\n傯\t偬\n傳\t传\n傴\t伛\n債\t债\n傷\t伤\n傾\t倾\n僂\t偻\n僅\t仅\n僉\t佥\n" +
            "僑\t侨\n僕\t仆\n僞\t伪\n僤\t𫢸\n僥\t侥\n僨\t偾\n僱\t雇\n價\t价\n儀\t仪\n儁\t俊\n儂\t侬\n億\t亿\n" +
            "儈\t侩\n儉\t俭\n儎\t傤\n儐\t傧\n儔\t俦\n儕\t侪\n儘\t尽\n償\t偿\n優\t优\n儲\t储\n儷\t俪\n儸\t㑩\n" +
            "儺\t傩\n儻\t傥\n儼\t俨\n兇\t凶\n兌\t兑\n兒\t儿\n兗\t兖\n內\t内\n兩\t两\n冊\t册\n冑\t胄\n冪\t幂\n" +
            "凈\t净\n凍\t冻\n凜\t凛\n凱\t凯\n別\t别\n刪\t删\n剄\t刭\n則\t则\n剋\t克\n剎\t刹\n剗\t刬\n剛\t刚\n" +
            "剝\t剥\n剮\t剐\n剴\t剀\n創\t创\n剷\t铲\n劃\t划\n劄\t札\n劇\t剧\n劉\t刘\n劊\t刽\n劌\t刿\n劍\t剑\n" +
            "劏\t㓥\n劑\t剂\n劚\t㔉\n勁\t劲\n動\t动\n務\t务\n勛\t勋\n勝\t胜\n勞\t劳\n勢\t势\n勣\t𪟝\n勩\t勚\n" +
            "勱\t劢\n勳\t勋\n勵\t励\n勸\t劝\n勻\t匀\n匭\t匦\n匯\t汇\n匱\t匮\n區\t区\n協\t协\n卹\t恤\n卻\t却\n" +
            "卽\t即\n厙\t厍\n厠\t厕\n厤\t历\n厭\t厌\n厲\t厉\n厴\t厣\n參\t参\n叄\t叁\n叢\t丛\n吒\t咤\n吳\t吴\n" +
            "吶\t呐\n呂\t吕\n咼\t呙\n員\t员\n唄\t呗\n唸\t念\n問\t问\n啓\t启\n啞\t哑\n啟\t启\n啢\t唡\n喎\t㖞\n" +
            "喚\t唤\n喪\t丧\n喫\t吃\n喬\t乔\n單\t单\n喲\t哟\n嗆\t呛\n嗇\t啬\n嗊\t唝\n嗎\t吗\n嗚\t呜\n嗩\t唢\n" +
            "嗰\t𠮶\n嗶\t哔\n嘆\t叹\n嘍\t喽\n嘓\t啯\n嘔\t呕\n嘖\t啧\n嘗\t尝\n嘜\t唛\n嘩\t哗\n嘮\t唠\n嘯\t啸\n" +
            "嘰\t叽\n嘵\t哓\n嘸\t呒\n嘽\t啴\n噁\t恶\n噓\t嘘\n噚\t㖊\n噝\t咝\n噠\t哒\n噥\t哝\n噦\t哕\n噯\t嗳\n" +
            "噲\t哙\n噴\t喷\n噸\t吨\n噹\t当\n嚀\t咛\n嚇\t吓\n嚌\t哜\n嚐\t尝\n嚕\t噜\n嚙\t啮\n嚥\t咽\n嚦\t呖\n" +
            "嚧\t𠰷\n嚨\t咙\n嚮\t向\n嚲\t亸\n嚳\t喾\n嚴\t严\n嚶\t嘤\n囀\t啭\n囁\t嗫\n囂\t嚣\n囅\t冁\n囈\t呓\n" +
            "囉\t啰\n囌\t苏\n囑\t嘱\n囪\t囱\n圇\t囵\n國\t国\n圍\t围\n園\t园\n圓\t圆\n圖\t图\n團\t团\n垻\t坝\n" +
            "埡\t垭\n埨\t𫭢\n埰\t采\n執\t执\n堅\t坚\n堊\t垩\n堖\t垴\n堝\t埚\n堯\t尧\n報\t报\n場\t场\n塊\t块\n" +
            "塋\t茔\n塏\t垲\n塒\t埘\n塗\t涂\n塚\t冢\n塢\t坞\n塤\t埙\n塵\t尘\n塸\t𫭟\n塹\t堑\n塿\t𪣻\n墊\t垫\n" +
            "墜\t坠\n墠\t𫮃\n墮\t堕\n墰\t坛\n墳\t坟\n墶\t垯\n墻\t墙\n墾\t垦\n壇\t坛\n壋\t垱\n壎\t埙\n壓\t压\n" +
            "壗\t𡋤\n壘\t垒\n壙\t圹\n壚\t垆\n壜\t坛\n壞\t坏\n壟\t垄\n壠\t垅\n壢\t坜\n壩\t坝\n壪\t塆\n壯\t壮\n" +
            "壺\t壶\n壼\t壸\n壽\t寿\n夠\t够\n夢\t梦\n夥\t伙\n夾\t夹\n奐\t奂\n奧\t奥\n奩\t奁\n奪\t夺\n奬\t奖\n" +
            "奮\t奋\n奼\t姹\n妝\t妆\n姍\t姗\n姦\t奸\n娙\t𫰛\n娛\t娱\n婁\t娄\n婦\t妇\n婭\t娅\n媧\t娲\n媯\t妫\n" +
            "媰\t㛀\n媼\t媪\n媽\t妈\n嫋\t袅\n嫗\t妪\n嫵\t妩\n嫺\t娴\n嫻\t娴\n嫿\t婳\n嬀\t妫\n嬃\t媭\n嬈\t娆\n" +
            "嬋\t婵\n嬌\t娇\n嬙\t嫱\n嬡\t嫒\n嬤\t嬷\n嬪\t嫔\n嬰\t婴\n嬸\t婶\n孃\t娘\n孋\t㛤\n孌\t娈\n孫\t孙\n" +
            "學\t学\n孻\t𡥧\n孿\t孪\n宮\t宫\n寀\t采\n寢\t寝\n實\t实\n寧\t宁\n審\t审\n寫\t写\n寬\t宽\n寵\t宠\n" +
            "寶\t宝\n將\t将\n專\t专\n尋\t寻\n對\t对\n導\t导\n尷\t尴\n屆\t届\n屍\t尸\n屓\t屃\n屜\t屉\n屢\t屡\n" +
            "層\t层\n屨\t屦\n屬\t属\n岡\t冈\n峯\t峰\n峴\t岘\n島\t岛\n峽\t峡\n崍\t崃\n崑\t昆\n崗\t岗\n崙\t仑\n" +
            "崢\t峥\n崬\t岽\n嵐\t岚\n嵗\t岁\n嵽\t𫶇\n嵾\t㟥\n嶁\t嵝\n嶄\t崭\n嶇\t岖\n嶔\t嵚\n嶗\t崂\n嶠\t峤\n" +
            "嶢\t峣\n嶧\t峄\n嶨\t峃\n嶮\t崄\n嶸\t嵘\n嶺\t岭\n嶼\t屿\n嶽\t岳\n巋\t岿\n巒\t峦\n巔\t巅\n巖\t岩\n" +
            "巘\t𪩘\n巰\t巯\n巹\t卺\n帥\t帅\n師\t师\n帳\t帐\n帶\t带\n幀\t帧\n幃\t帏\n幓\t㡎\n幗\t帼\n幘\t帻\n" +
            "幟\t帜\n幣\t币\n幫\t帮\n幬\t帱\n幷\t并\n幹\t干\n幾\t几\n庫\t库\n廁\t厕\n廂\t厢\n廄\t厩\n廈\t厦\n" +
            "廎\t庼\n廕\t荫\n廚\t厨\n廝\t厮\n廞\t𫷷\n廟\t庙\n廠\t厂\n廡\t庑\n廢\t废\n廣\t广\n廩\t廪\n廬\t庐\n" +
            "廳\t厅\n弒\t弑\n弔\t吊\n弳\t弪\n張\t张\n強\t强\n彄\t𫸩\n彆\t别\n彈\t弹\n彌\t弥\n彎\t弯\n彔\t录\n" +
            "彙\t汇\n彠\t彟\n彥\t彦\n彫\t雕\n彲\t彨\n彿\t佛\n後\t后\n徑\t径\n從\t从\n徠\t徕\n復\t复\n徵\t征\n" +
            "徹\t彻\n恆\t恒\n恥\t耻\n悅\t悦\n悞\t悮\n悵\t怅\n悶\t闷\n悽\t凄\n惡\t恶\n惱\t恼\n惲\t恽\n惻\t恻\n" +
            "愛\t爱\n愜\t惬\n愨\t悫\n愴\t怆\n愷\t恺\n愾\t忾\n慄\t栗\n態\t态\n慍\t愠\n慘\t惨\n慚\t惭\n慟\t恸\n" +
            "慣\t惯\n慤\t悫\n慪\t怄\n慫\t怂\n慮\t虑\n慳\t悭\n慶\t庆\n慺\t㥪\n慼\t戚\n慾\t欲\n憂\t忧\n憊\t惫\n" +
            "憐\t怜\n憑\t凭\n憒\t愦\n憖\t慭\n憚\t惮\n憤\t愤\n憫\t悯\n憮\t怃\n憲\t宪\n憶\t忆\n懇\t恳\n應\t应\n" +
            "懌\t怿\n懍\t懔\n懞\t蒙\n懟\t怼\n懣\t懑\n懤\t㤽\n懨\t恹\n懲\t惩\n懶\t懒\n懷\t怀\n懸\t悬\n懺\t忏\n" +
            "懼\t惧\n懾\t慑\n戀\t恋\n戇\t戆\n戔\t戋\n戧\t戗\n戩\t戬\n戰\t战\n戱\t戯\n戲\t戏\n戶\t户\n扞\t捍\n" +
            "拋\t抛\n拚\t拼\n挩\t捝\n挱\t挲\n挾\t挟\n捨\t舍\n捫\t扪\n捱\t挨\n捲\t卷\n掃\t扫\n掄\t抡\n掆\t㧏\n" +
            "掗\t挜\n掙\t挣\n掛\t挂\n採\t采\n揀\t拣\n揚\t扬\n換\t换\n揮\t挥\n揯\t搄\n損\t损\n搖\t摇\n搗\t捣\n" +
            "搧\t扇\n搵\t揾\n搶\t抢\n摑\t掴\n摜\t掼\n摟\t搂\n摯\t挚\n摳\t抠\n摶\t抟\n摺\t折\n摻\t掺\n撈\t捞\n" +
            "撏\t挦\n撐\t撑\n撓\t挠\n撝\t㧑\n撟\t挢\n撣\t掸\n撥\t拨\n撫\t抚\n撲\t扑\n撳\t揿\n撻\t挞\n撾\t挝\n" +
            "撿\t捡\n擁\t拥\n擄\t掳\n擇\t择\n擊\t击\n擋\t挡\n擓\t㧟\n擔\t担\n據\t据\n擠\t挤\n擡\t抬\n擣\t捣\n" +
            "擬\t拟\n擯\t摈\n擰\t拧\n擱\t搁\n擲\t掷\n擴\t扩\n擷\t撷\n擺\t摆\n擻\t擞\n擼\t撸\n擽\t㧰\n擾\t扰\n" +
            "攄\t摅\n攆\t撵\n攏\t拢\n攔\t拦\n攖\t撄\n攙\t搀\n攛\t撺\n攜\t携\n攝\t摄\n攢\t攒\n攣\t挛\n攤\t摊\n" +
            "攪\t搅\n攬\t揽\n敎\t教\n敓\t敚\n敗\t败\n敘\t叙\n敵\t敌\n數\t数\n斂\t敛\n斃\t毙\n斆\t敩\n斕\t斓\n" +
            "斬\t斩\n斷\t断\n於\t于\n旂\t旗\n旣\t既\n昇\t升\n時\t时\n晉\t晋\n晛\t𬀪\n晝\t昼\n暈\t晕\n暉\t晖\n" +
            "暐\t𬀩\n暘\t旸\n暢\t畅\n暫\t暂\n曄\t晔\n曆\t历\n曇\t昙\n曉\t晓\n曏\t向\n曖\t暧\n曠\t旷\n曥\t𣆐\n" +
            "曨\t昽\n曬\t晒\n書\t书\n會\t会\n朥\t𦛨\n朧\t胧\n朮\t术\n東\t东\n枴\t拐\n柵\t栅\n柺\t拐\n査\t查\n" +
            "桱\t𣐕\n桿\t杆\n梔\t栀\n梘\t枧\n梜\t𬂩\n條\t条\n梟\t枭\n梲\t棁\n棄\t弃\n棊\t棋\n棖\t枨\n棗\t枣\n" +
            "棟\t栋\n棡\t㭎\n棧\t栈\n棲\t栖\n棶\t梾\n椏\t桠\n椲\t㭏\n楊\t杨\n楓\t枫\n楨\t桢\n業\t业\n極\t极\n" +
            "榘\t矩\n榦\t干\n榪\t杩\n榮\t荣\n榲\t榅\n榿\t桤\n構\t构\n槍\t枪\n槓\t杠\n槤\t梿\n槧\t椠\n槨\t椁\n" +
            "槮\t椮\n槳\t桨\n槶\t椢\n槼\t椝\n樁\t桩\n樂\t乐\n樅\t枞\n樑\t梁\n樓\t楼\n標\t标\n樞\t枢\n樢\t㭤\n" +
            "樣\t样\n樧\t榝\n樫\t㭴\n樳\t桪\n樸\t朴\n樹\t树\n樺\t桦\n樿\t椫\n橈\t桡\n橋\t桥\n機\t机\n橢\t椭\n" +
            "橫\t横\n橯\t𣓿\n檁\t檩\n檉\t柽\n檔\t档\n檜\t桧\n檟\t槚\n檢\t检\n檣\t樯\n檮\t梼\n檯\t台\n檳\t槟\n" +
            "檸\t柠\n檻\t槛\n櫃\t柜\n櫍\t𬃊\n櫓\t橹\n櫚\t榈\n櫛\t栉\n櫝\t椟\n櫞\t橼\n櫟\t栎\n櫥\t橱\n櫧\t槠\n" +
            "櫨\t栌\n櫪\t枥\n櫫\t橥\n櫬\t榇\n櫱\t蘖\n櫳\t栊\n櫸\t榉\n櫻\t樱\n欄\t栏\n欅\t榉\n權\t权\n欏\t椤\n" +
            "欒\t栾\n欓\t𣗋\n欖\t榄\n欞\t棂\n欽\t钦\n歎\t叹\n歐\t欧\n歟\t欤\n歡\t欢\n歲\t岁\n歷\t历\n歸\t归\n" +
            "歿\t殁\n殘\t残\n殞\t殒\n殤\t殇\n殨\t㱮\n殫\t殚\n殭\t僵\n殮\t殓\n殯\t殡\n殰\t㱩\n殲\t歼\n殺\t杀\n" +
            "殻\t壳\n殼\t壳\n毀\t毁\n毆\t殴\n毿\t毵\n氂\t牦\n氈\t毡\n氌\t氇\n氣\t气\n氫\t氢\n氬\t氩\n氳\t氲\n" +
            "氾\t泛\n汎\t泛\n汙\t污\n決\t决\n沒\t没\n沖\t冲\n況\t况\n泝\t溯\n洩\t泄\n洶\t汹\n浹\t浃\n浿\t𬇙\n" +
            "涇\t泾\n涗\t涚\n涼\t凉\n淒\t凄\n淚\t泪\n淥\t渌\n淨\t净\n淩\t凌\n淪\t沦\n淵\t渊\n淶\t涞\n淺\t浅\n" +
            "渙\t涣\n減\t减\n渢\t沨\n渦\t涡\n測\t测\n渾\t浑\n湊\t凑\n湋\t𣲗\n湞\t浈\n湧\t涌\n湯\t汤\n溈\t沩\n" +
            "準\t准\n溝\t沟\n溫\t温\n溮\t浉\n溳\t涢\n溼\t湿\n滄\t沧\n滅\t灭\n滌\t涤\n滎\t荥\n滙\t汇\n滬\t沪\n" +
            "滯\t滞\n滲\t渗\n滷\t卤\n滸\t浒\n滻\t浐\n滾\t滚\n滿\t满\n漁\t渔\n漊\t溇\n漍\t𬇹\n漚\t沤\n漢\t汉\n" +
            "漣\t涟\n漬\t渍\n漲\t涨\n漵\t溆\n漸\t渐\n漿\t浆\n潁\t颍\n潑\t泼\n潔\t洁\n潕\t𣲘\n潙\t沩\n潚\t㴋\n" +
            "潛\t潜\n潤\t润\n潯\t浔\n潰\t溃\n潷\t滗\n潿\t涠\n澀\t涩\n澆\t浇\n澇\t涝\n澐\t沄\n澗\t涧\n澠\t渑\n" +
            "澤\t泽\n澦\t滪\n澩\t泶\n澫\t𬇕\n澮\t浍\n澱\t淀\n澾\t㳠\n濁\t浊\n濃\t浓\n濄\t㳡\n濆\t𣸣\n濕\t湿\n" +
            "濘\t泞\n濚\t溁\n濛\t蒙\n濜\t浕\n濟\t济\n濤\t涛\n濧\t㳔\n濫\t滥\n濰\t潍\n濱\t滨\n濺\t溅\n濼\t泺\n" +
            "濾\t滤\n瀂\t澛\n瀅\t滢\n瀆\t渎\n瀇\t㲿\n瀉\t泻\n瀋\t沈\n瀏\t浏\n瀕\t濒\n瀘\t泸\n瀝\t沥\n瀟\t潇\n" +
            "瀠\t潆\n瀦\t潴\n瀧\t泷\n瀨\t濑\n瀰\t弥\n瀲\t潋\n瀾\t澜\n灃\t沣\n灄\t滠\n灑\t洒\n灒\t𪷽\n灕\t漓\n" +
            "灘\t滩\n灙\t𣺼\n灝\t灏\n灡\t㳕\n灣\t湾\n灤\t滦\n灧\t滟\n灩\t滟\n災\t灾\n為\t为\n烏\t乌\n烴\t烃\n" +
            "無\t无\n煉\t炼\n煒\t炜\n煙\t烟\n煢\t茕\n煥\t焕\n煩\t烦\n煬\t炀\n煱\t㶽\n熅\t煴\n熒\t荧\n熗\t炝\n" +
            "熰\t𬉼\n熱\t热\n熲\t颎\n熾\t炽\n燀\t𬊤\n燁\t烨\n燈\t灯\n燉\t炖\n燒\t烧\n燖\t𬊈\n燙\t烫\n燜\t焖\n" +
            "營\t营\n燦\t灿\n燬\t毁\n燭\t烛\n燴\t烩\n燶\t㶶\n燻\t熏\n燼\t烬\n燾\t焘\n爍\t烁\n爐\t炉\n爛\t烂\n" +
            "爭\t争\n爲\t为\n爺\t爷\n爾\t尔\n牀\t床\n牆\t墙\n牘\t牍\n牴\t抵\n牽\t牵\n犖\t荦\n犛\t牦\n犢\t犊\n" +
            "犧\t牺\n狀\t状\n狹\t狭\n狽\t狈\n猙\t狰\n猶\t犹\n猻\t狲\n獁\t犸\n獃\t呆\n獄\t狱\n獅\t狮\n獎\t奖\n" +
            "獨\t独\n獪\t狯\n獫\t猃\n獮\t狝\n獰\t狞\n獱\t㺍\n獲\t获\n獵\t猎\n獷\t犷\n獸\t兽\n獺\t獭\n獻\t献\n" +
            "獼\t猕\n玀\t猡\n現\t现\n琱\t雕\n琺\t珐\n琿\t珲\n瑋\t玮\n瑒\t玚\n瑣\t琐\n瑤\t瑶\n瑩\t莹\n瑪\t玛\n" +
            "瑲\t玱\n璉\t琏\n璊\t𫞩\n璕\t𬍤\n璗\t𬍡\n璡\t琎\n璣\t玑\n璦\t瑷\n璫\t珰\n璯\t㻅\n環\t环\n璵\t玙\n" +
            "璸\t瑸\n璽\t玺\n璿\t璇\n瓅\t𬍛\n瓊\t琼\n瓏\t珑\n瓔\t璎\n瓚\t瓒\n瓛\t𤩽\n甌\t瓯\n甕\t瓮\n產\t产\n" +
            "産\t产\n畝\t亩\n畢\t毕\n畫\t画\n異\t异\n畵\t画\n當\t当\n疇\t畴\n疊\t叠\n痙\t痉\n痠\t酸\n痾\t疴\n" +
            "瘂\t痖\n瘋\t疯\n瘍\t疡\n瘓\t痪\n瘞\t瘗\n瘡\t疮\n瘧\t疟\n瘮\t瘆\n瘲\t疭\n瘺\t瘘\n瘻\t瘘\n療\t疗\n" +
            "癆\t痨\n癇\t痫\n癉\t瘅\n癒\t愈\n癘\t疠\n癟\t瘪\n癡\t痴\n癢\t痒\n癤\t疖\n癥\t症\n癧\t疬\n癩\t癞\n" +
            "癬\t癣\n癭\t瘿\n癮\t瘾\n癰\t痈\n癱\t瘫\n癲\t癫\n發\t发\n皁\t皂\n皚\t皑\n皰\t疱\n皸\t皲\n皺\t皱\n" +
            "盃\t杯\n盜\t盗\n盞\t盏\n盡\t尽\n監\t监\n盤\t盘\n盧\t卢\n盪\t荡\n眞\t真\n眥\t眦\n眾\t众\n睍\t𪾢\n" +
            "睏\t困\n睜\t睁\n睞\t睐\n瞘\t眍\n瞜\t䁖\n瞞\t瞒\n瞶\t瞆\n瞼\t睑\n矇\t蒙\n矓\t眬\n矚\t瞩\n矯\t矫\n" +
            "硃\t朱\n硜\t硁\n硤\t硖\n硨\t砗\n硯\t砚\n碕\t埼\n碩\t硕\n碭\t砀\n碸\t砜\n確\t确\n碼\t码\n碽\t䂵\n" +
            "磑\t硙\n磚\t砖\n磠\t硵\n磣\t碜\n磧\t碛\n磯\t矶\n磽\t硗\n磾\t䃅\n礄\t硚\n礎\t础\n礐\t𬒈\n礙\t碍\n" +
            "礦\t矿\n礪\t砺\n礫\t砾\n礬\t矾\n礱\t砻\n祕\t秘\n祿\t禄\n禍\t祸\n禎\t祯\n禕\t祎\n禡\t祃\n禦\t御\n" +
            "禪\t禅\n禮\t礼\n禰\t祢\n禱\t祷\n禿\t秃\n秈\t籼\n稅\t税\n稈\t秆\n稏\t䅉\n稜\t棱\n稟\t禀\n種\t种\n" +
            "稱\t称\n穀\t谷\n穇\t䅟\n穌\t稣\n積\t积\n穎\t颖\n穠\t秾\n穡\t穑\n穢\t秽\n穩\t稳\n穫\t获\n穭\t穞\n" +
            "窩\t窝\n窪\t洼\n窮\t穷\n窯\t窑\n窵\t窎\n窶\t窭\n窺\t窥\n竄\t窜\n竅\t窍\n竇\t窦\n竈\t灶\n竊\t窃\n" +
            "竪\t竖\n競\t竞\n筆\t笔\n筍\t笋\n筧\t笕\n筴\t䇲\n箇\t个\n箋\t笺\n箏\t筝\n箚\t札\n節\t节\n範\t范\n" +
            "築\t筑\n篋\t箧\n篔\t筼\n篠\t筿\n篢\t𬕂\n篤\t笃\n篩\t筛\n篳\t筚\n篸\t𥮾\n簀\t箦\n簍\t篓\n簑\t蓑\n" +
            "簞\t箪\n簡\t简\n簣\t篑\n簫\t箫\n簹\t筜\n簽\t签\n簾\t帘\n籃\t篮\n籅\t𥫣\n籌\t筹\n籔\t䉤\n籙\t箓\n" +
            "籛\t篯\n籜\t箨\n籟\t籁\n籠\t笼\n籤\t签\n籩\t笾\n籪\t簖\n籬\t篱\n籮\t箩\n籲\t吁\n粵\t粤\n糉\t粽\n" +
            "糝\t糁\n糞\t粪\n糧\t粮\n糰\t团\n糲\t粝\n糴\t籴\n糶\t粜\n糹\t纟\n糾\t纠\n紀\t纪\n紂\t纣\n紃\t𬘓\n" +
            "約\t约\n紅\t红\n紆\t纡\n紇\t纥\n紈\t纨\n紉\t纫\n紋\t纹\n納\t纳\n紐\t纽\n紓\t纾\n純\t纯\n紕\t纰\n" +
            "紖\t纼\n紗\t纱\n紘\t纮\n紙\t纸\n級\t级\n紛\t纷\n紜\t纭\n紝\t纴\n紞\t𬘘\n紡\t纺\n紬\t䌷\n紮\t扎\n" +
            "細\t细\n紱\t绂\n紲\t绁\n紳\t绅\n紵\t纻\n紹\t绍\n紺\t绀\n紼\t绋\n紿\t绐\n絀\t绌\n終\t终\n絃\t弦\n" +
            "組\t组\n絅\t䌹\n絆\t绊\n絎\t绗\n結\t结\n絕\t绝\n絛\t绦\n絝\t绔\n絞\t绞\n絡\t络\n絢\t绚\n給\t给\n" +
            "絨\t绒\n絪\t𬘡\n絰\t绖\n統\t统\n絲\t丝\n絳\t绛\n絶\t绝\n絹\t绢\n絺\t𫄨\n綁\t绑\n綃\t绡\n綄\t𬘫\n" +
            "綆\t绠\n綈\t绨\n綉\t绣\n綌\t绤\n綎\t𬘩\n綏\t绥\n綐\t䌼\n綑\t捆\n經\t经\n綖\t𫄧\n綜\t综\n綝\t𬘭\n" +
            "綞\t缍\n綠\t绿\n綡\t𫟅\n綢\t绸\n綣\t绻\n綧\t𬘯\n綪\t𬘬\n綫\t线\n綬\t绶\n維\t维\n綯\t绹\n綰\t绾\n" +
            "綱\t纲\n網\t网\n綳\t绷\n綴\t缀\n綵\t彩\n綸\t纶\n綹\t绺\n綺\t绮\n綻\t绽\n綽\t绰\n綾\t绫\n綿\t绵\n" +
            "緄\t绲\n緇\t缁\n緊\t紧\n緋\t绯\n緑\t绿\n緒\t绪\n緓\t绬\n緔\t绱\n緗\t缃\n緘\t缄\n緙\t缂\n線\t线\n" +
            "緝\t缉\n緞\t缎\n締\t缔\n緡\t缗\n緣\t缘\n緦\t缌\n編\t编\n緩\t缓\n緬\t缅\n緯\t纬\n緱\t缑\n緲\t缈\n" +
            "練\t练\n緶\t缏\n緹\t缇\n緻\t致\n緼\t缊\n縈\t萦\n縉\t缙\n縊\t缢\n縋\t缒\n縐\t绉\n縑\t缣\n縕\t缊\n" +
            "縗\t缞\n縛\t缚\n縝\t缜\n縞\t缟\n縟\t缛\n縣\t县\n縧\t绦\n縫\t缝\n縭\t缡\n縮\t缩\n縯\t𬙂\n縱\t纵\n" +
            "縲\t缧\n縳\t䌸\n縴\t纤\n縵\t缦\n縶\t絷\n縷\t缕\n縹\t缥\n總\t总\n績\t绩\n繃\t绷\n繅\t缫\n繆\t缪\n" +
            "繒\t缯\n織\t织\n繕\t缮\n繚\t缭\n繞\t绕\n繡\t绣\n繢\t缋\n繩\t绳\n繪\t绘\n繫\t系\n繭\t茧\n繮\t缰\n" +
            "繯\t缳\n繰\t缲\n繳\t缴\n繶\t𫄷\n繸\t䍁\n繹\t绎\n繻\t𦈡\n繼\t继\n繽\t缤\n繾\t缱\n繿\t䍀\n纁\t𫄸\n" +
            "纆\t𬙊\n纇\t颣\n纈\t缬\n纊\t纩\n續\t续\n纍\t累\n纏\t缠\n纓\t缨\n纔\t才\n纕\t𬙋\n纖\t纤\n纘\t缵\n" +
            "纜\t缆\n缽\t钵\n罃\t䓨\n罈\t坛\n罌\t罂\n罎\t坛\n罰\t罚\n罵\t骂\n罷\t罢\n羅\t罗\n羆\t罴\n羈\t羁\n" +
            "羋\t芈\n羣\t群\n羥\t羟\n羨\t羡\n義\t义\n羶\t膻\n習\t习\n翫\t玩\n翬\t翚\n翹\t翘\n翽\t翙\n耬\t耧\n" +
            "耮\t耢\n聖\t圣\n聞\t闻\n聯\t联\n聰\t聪\n聲\t声\n聳\t耸\n聵\t聩\n聶\t聂\n職\t职\n聹\t聍\n聽\t听\n" +
            "聾\t聋\n肅\t肃\n脅\t胁\n脈\t脉\n脛\t胫\n脣\t唇\n脩\t修\n脫\t脱\n脹\t胀\n腎\t肾\n腖\t胨\n腡\t脶\n" +
            "腦\t脑\n腫\t肿\n腳\t脚\n腸\t肠\n膃\t腽\n膕\t腘\n膚\t肤\n膞\t䏝\n膠\t胶\n膢\t𦝼\n膩\t腻\n膽\t胆\n" +
            "膾\t脍\n膿\t脓\n臉\t脸\n臍\t脐\n臏\t膑\n臘\t腊\n臚\t胪\n臟\t脏\n臠\t脔\n臢\t臜\n臥\t卧\n臨\t临\n" +
            "臺\t台\n與\t与\n興\t兴\n舉\t举\n舊\t旧\n舖\t铺\n舘\t馆\n艙\t舱\n艤\t舣\n艦\t舰\n艫\t舻\n艱\t艰\n" +
            "艷\t艳\n芻\t刍\n苧\t苎\n茲\t兹\n荊\t荆\n莊\t庄\n莖\t茎\n莢\t荚\n莧\t苋\n華\t华\n菴\t庵\n菸\t烟\n" +
            "萇\t苌\n萊\t莱\n萬\t万\n萴\t荝\n萵\t莴\n葉\t叶\n葒\t荭\n葤\t荮\n葦\t苇\n葯\t药\n葷\t荤\n蒍\t𫇭\n" +
            "蒐\t搜\n蒓\t莼\n蒔\t莳\n蒕\t蒀\n蒞\t莅\n蒼\t苍\n蓀\t荪\n蓆\t席\n蓋\t盖\n蓮\t莲\n蓯\t苁\n蓴\t莼\n" +
            "蓽\t荜\n蔄\t𬜬\n蔔\t卜\n蔘\t参\n蔞\t蒌\n蔣\t蒋\n蔥\t葱\n蔦\t茑\n蔭\t荫\n蔯\t𫈟\n蔿\t𫇭\n蕁\t荨\n" +
            "蕆\t蒇\n蕎\t荞\n蕒\t荬\n蕓\t芸\n蕕\t莸\n蕘\t荛\n蕢\t蒉\n蕩\t荡\n蕪\t芜\n蕭\t萧\n蕷\t蓣\n薀\t蕰\n" +
            "薈\t荟\n薊\t蓟\n薌\t芗\n薑\t姜\n薔\t蔷\n薘\t荙\n薟\t莶\n薦\t荐\n薩\t萨\n薴\t苧\n薵\t䓓\n薹\t苔\n" +
            "薺\t荠\n藍\t蓝\n藎\t荩\n藝\t艺\n藥\t药\n藪\t薮\n藭\t䓖\n藴\t蕴\n藶\t苈\n藹\t蔼\n藺\t蔺\n蘀\t萚\n" +
            "蘄\t蕲\n蘆\t芦\n蘇\t苏\n蘊\t蕴\n蘋\t苹\n蘚\t藓\n蘞\t蔹\n蘟\t𦻕\n蘢\t茏\n蘭\t兰\n蘺\t蓠\n蘿\t萝\n" +
            "虆\t蔂\n虉\t𬟁\n處\t处\n虛\t虚\n虜\t虏\n號\t号\n虧\t亏\n虯\t虬\n蛺\t蛱\n蛻\t蜕\n蜆\t蚬\n蝀\t𬟽\n" +
            "蝕\t蚀\n蝟\t猬\n蝦\t虾\n蝨\t虱\n蝸\t蜗\n螄\t蛳\n螞\t蚂\n螢\t萤\n螮\t䗖\n螻\t蝼\n螿\t螀\n蟄\t蛰\n" +
            "蟈\t蝈\n蟎\t螨\n蟣\t虮\n蟬\t蝉\n蟯\t蛲\n蟲\t虫\n蟳\t𫊻\n蟶\t蛏\n蟻\t蚁\n蠁\t蚃\n蠅\t蝇\n蠆\t虿\n" +
            "蠍\t蝎\n蠐\t蛴\n蠑\t蝾\n蠔\t蚝\n蠟\t蜡\n蠣\t蛎\n蠨\t蟏\n蠱\t蛊\n蠶\t蚕\n蠻\t蛮\n衆\t众\n衊\t蔑\n" +
            "術\t术\n衕\t同\n衚\t胡\n衛\t卫\n衝\t冲\n袞\t衮\n袷\t夹\n裊\t袅\n裏\t里\n補\t补\n裝\t装\n裡\t里\n" +
            "製\t制\n複\t复\n褌\t裈\n褘\t袆\n褲\t裤\n褳\t裢\n褸\t褛\n褻\t亵\n襀\t𫌀\n襇\t裥\n襉\t裥\n襏\t袯\n" +
            "襖\t袄\n襝\t裣\n襠\t裆\n襤\t褴\n襪\t袜\n襬\t摆\n襯\t衬\n襲\t袭\n襴\t襕\n覈\t核\n見\t见\n覎\t觃\n" +
            "規\t规\n覓\t觅\n視\t视\n覘\t觇\n覡\t觋\n覥\t觍\n覦\t觎\n親\t亲\n覬\t觊\n覯\t觏\n覲\t觐\n覷\t觑\n" +
            "覺\t觉\n覽\t览\n覿\t觌\n觀\t观\n觴\t觞\n觶\t觯\n觸\t触\n訁\t讠\n訂\t订\n訃\t讣\n計\t计\n訊\t讯\n" +
            "訌\t讧\n討\t讨\n訏\t𬣙\n訐\t讦\n訒\t讱\n訓\t训\n訕\t讪\n訖\t讫\n託\t托\n記\t记\n訛\t讹\n訝\t讶\n" +
            "訟\t讼\n訢\t䜣\n訣\t诀\n訥\t讷\n訩\t讻\n訪\t访\n設\t设\n許\t许\n訴\t诉\n訶\t诃\n診\t诊\n註\t注\n" +
            "証\t证\n詀\t𧮪\n詁\t诂\n詆\t诋\n詎\t讵\n詐\t诈\n詒\t诒\n詔\t诏\n評\t评\n詖\t诐\n詗\t诇\n詘\t诎\n" +
            "詛\t诅\n詝\t𬣞\n詞\t词\n詠\t咏\n詡\t诩\n詢\t询\n詣\t诣\n試\t试\n詩\t诗\n詪\t𬣳\n詫\t诧\n詬\t诟\n" +
            "詭\t诡\n詮\t诠\n詰\t诘\n話\t话\n該\t该\n詳\t详\n詵\t诜\n詷\t𫍣\n詼\t诙\n詿\t诖\n誄\t诔\n誅\t诛\n" +
            "誆\t诓\n誇\t夸\n誌\t志\n認\t认\n誑\t诳\n誒\t诶\n誕\t诞\n誘\t诱\n誚\t诮\n語\t语\n誠\t诚\n誡\t诫\n" +
            "誣\t诬\n誤\t误\n誥\t诰\n誦\t诵\n誨\t诲\n說\t说\n説\t说\n誰\t谁\n課\t课\n誶\t谇\n誹\t诽\n誼\t谊\n" +
            "誾\t訚\n調\t调\n諂\t谄\n諄\t谆\n談\t谈\n諉\t诿\n請\t请\n諍\t诤\n諏\t诹\n諑\t诼\n諒\t谅\n諓\t𬣡\n" +
            "論\t论\n諗\t谂\n諛\t谀\n諜\t谍\n諝\t谞\n諞\t谝\n諟\t𬤊\n諡\t谥\n諢\t诨\n諤\t谔\n諦\t谛\n諧\t谐\n" +
            "諫\t谏\n諭\t谕\n諮\t咨\n諱\t讳\n諲\t𬤇\n諳\t谙\n諴\t𫍯\n諶\t谌\n諷\t讽\n諸\t诸\n諺\t谚\n諼\t谖\n" +
            "諾\t诺\n謀\t谋\n謁\t谒\n謂\t谓\n謄\t誊\n謅\t诌\n謊\t谎\n謎\t谜\n謏\t𫍲\n謐\t谧\n謔\t谑\n謖\t谡\n" +
            "謗\t谤\n謙\t谦\n謚\t谥\n講\t讲\n謝\t谢\n謠\t谣\n謡\t谣\n謨\t谟\n謫\t谪\n謬\t谬\n謭\t谫\n謳\t讴\n" +
            "謹\t谨\n謾\t谩\n譁\t哗\n證\t证\n譎\t谲\n譏\t讥\n譓\t𬤝\n譖\t谮\n識\t识\n譙\t谯\n譚\t谭\n譜\t谱\n" +
            "譞\t𫍽\n譟\t噪\n譫\t谵\n譭\t毁\n譯\t译\n議\t议\n譴\t谴\n護\t护\n譸\t诪\n譽\t誉\n譾\t谫\n讀\t读\n" +
            "讅\t谉\n變\t变\n讋\t詟\n讌\t䜩\n讎\t雠\n讒\t谗\n讓\t让\n讕\t谰\n讖\t谶\n讚\t赞\n讜\t谠\n讞\t谳\n" +
            "谿\t溪\n豈\t岂\n豎\t竖\n豐\t丰\n豔\t艳\n豬\t猪\n豶\t豮\n貍\t狸\n貓\t猫\n貙\t䝙\n貝\t贝\n貞\t贞\n" +
            "貟\t贠\n負\t负\n財\t财\n貢\t贡\n貧\t贫\n貨\t货\n販\t贩\n貪\t贪\n貫\t贯\n責\t责\n貯\t贮\n貰\t贳\n" +
            "貲\t赀\n貳\t贰\n貴\t贵\n貶\t贬\n買\t买\n貸\t贷\n貺\t贶\n費\t费\n貼\t贴\n貽\t贻\n貿\t贸\n賀\t贺\n" +
            "賁\t贲\n賂\t赂\n賃\t赁\n賄\t贿\n賅\t赅\n資\t资\n賈\t贾\n賊\t贼\n賑\t赈\n賒\t赊\n賓\t宾\n賕\t赇\n" +
            "賙\t赒\n賚\t赉\n賜\t赐\n賞\t赏\n賠\t赔\n賡\t赓\n賢\t贤\n賣\t卖\n賤\t贱\n賦\t赋\n賧\t赕\n質\t质\n" +
            "賫\t赍\n賬\t账\n賭\t赌\n賰\t䞐\n賴\t赖\n賵\t赗\n賺\t赚\n賻\t赙\n購\t购\n賽\t赛\n賾\t赜\n贄\t贽\n" +
            "贅\t赘\n贇\t赟\n贈\t赠\n贊\t赞\n贋\t赝\n贍\t赡\n贏\t赢\n贐\t赆\n贓\t赃\n贔\t赑\n贖\t赎\n贗\t赝\n" +
            "贛\t赣\n贜\t赃\n赬\t赪\n趕\t赶\n趙\t赵\n趨\t趋\n趲\t趱\n跡\t迹\n踐\t践\n踰\t逾\n踴\t踊\n蹌\t跄\n" +
            "蹕\t跸\n蹟\t迹\n蹠\t跖\n蹣\t蹒\n蹤\t踪\n蹺\t跷\n躂\t跶\n躉\t趸\n躊\t踌\n躋\t跻\n躍\t跃\n躎\t䟢\n" +
            "躑\t踯\n躒\t跞\n躓\t踬\n躕\t蹰\n躚\t跹\n躡\t蹑\n躥\t蹿\n躦\t躜\n躪\t躏\n軀\t躯\n車\t车\n軋\t轧\n" +
            "軌\t轨\n軍\t军\n軏\t𫐄\n軑\t轪\n軒\t轩\n軔\t轫\n軛\t轭\n軝\t𬨂\n軟\t软\n軤\t轷\n軫\t轸\n軲\t轱\n" +
            "軸\t轴\n軹\t轵\n軺\t轺\n軻\t轲\n軼\t轶\n軾\t轼\n較\t较\n輄\t𨐈\n輅\t辂\n輇\t辁\n輈\t辀\n載\t载\n" +
            "輊\t轾\n輋\t𪨶\n輒\t辄\n輓\t挽\n輔\t辅\n輕\t轻\n輗\t𫐐\n輛\t辆\n輜\t辎\n輝\t辉\n輞\t辋\n輟\t辍\n" +
            "輥\t辊\n輦\t辇\n輩\t辈\n輪\t轮\n輬\t辌\n輮\t𫐓\n輯\t辑\n輳\t辏\n輶\t𬨎\n輸\t输\n輻\t辐\n輼\t辒\n" +
            "輾\t辗\n輿\t舆\n轀\t辒\n轂\t毂\n轄\t辖\n轅\t辕\n轆\t辘\n轉\t转\n轍\t辙\n轎\t轿\n轔\t辚\n轟\t轰\n" +
            "轡\t辔\n轢\t轹\n轤\t轳\n辦\t办\n辭\t辞\n辮\t辫\n辯\t辩\n農\t农\n迴\t回\n逕\t径\n這\t这\n連\t连\n" +
            "週\t周\n進\t进\n遊\t游\n運\t运\n過\t过\n達\t达\n違\t违\n遙\t遥\n遜\t逊\n遞\t递\n遠\t远\n遡\t溯\n" +
            "適\t适\n遲\t迟\n遶\t绕\n遷\t迁\n選\t选\n遺\t遗\n遼\t辽\n邁\t迈\n還\t还\n邇\t迩\n邊\t边\n邏\t逻\n" +
            "邐\t逦\n郟\t郏\n郵\t邮\n鄆\t郓\n鄉\t乡\n鄒\t邹\n鄔\t邬\n鄖\t郧\n鄧\t邓\n鄩\t𬩽\n鄭\t郑\n鄰\t邻\n" +
            "鄲\t郸\n鄳\t𫑡\n鄴\t邺\n鄶\t郐\n鄺\t邝\n酇\t酂\n酈\t郦\n醃\t腌\n醖\t酝\n醜\t丑\n醞\t酝\n醟\t蒏\n" +
            "醣\t糖\n醫\t医\n醬\t酱\n醱\t酦\n醲\t𬪩\n釀\t酿\n釁\t衅\n釃\t酾\n釅\t酽\n釋\t释\n釐\t厘\n釒\t钅\n" +
            "釓\t钆\n釔\t钇\n釕\t钌\n釗\t钊\n釘\t钉\n釙\t钋\n針\t针\n釣\t钓\n釤\t钐\n釦\t扣\n釧\t钏\n釩\t钒\n" +
            "釴\t𬬩\n釵\t钗\n釷\t钍\n釹\t钕\n釺\t钎\n釾\t䥺\n釿\t𬬱\n鈀\t钯\n鈁\t钫\n鈃\t钘\n鈄\t钭\n鈅\t钥\n" +
            "鈇\t𫓧\n鈈\t钚\n鈉\t钠\n鈍\t钝\n鈎\t钩\n鈐\t钤\n鈑\t钣\n鈒\t钑\n鈔\t钞\n鈕\t钮\n鈞\t钧\n鈡\t钟\n" +
            "鈣\t钙\n鈥\t钬\n鈦\t钛\n鈧\t钪\n鈮\t铌\n鈰\t铈\n鈳\t钶\n鈴\t铃\n鈷\t钴\n鈸\t钹\n鈹\t铍\n鈺\t钰\n" +
            "鈽\t钸\n鈾\t铀\n鈿\t钿\n鉀\t钾\n鉅\t巨\n鉆\t钻\n鉈\t铊\n鉉\t铉\n鉊\t𬬿\n鉋\t铇\n鉍\t铋\n鉑\t铂\n" +
            "鉕\t钷\n鉗\t钳\n鉚\t铆\n鉛\t铅\n鉝\t𫟷\n鉞\t钺\n鉢\t钵\n鉤\t钩\n鉥\t𬬸\n鉦\t钲\n鉧\t𬭁\n鉬\t钼\n" +
            "鉭\t钽\n鉮\t𬬹\n鉳\t锫\n鉶\t铏\n鉷\t𫟹\n鉸\t铰\n鉺\t铒\n鉻\t铬\n鉿\t铪\n銀\t银\n銃\t铳\n銅\t铜\n" +
            "銈\t𫓯\n銍\t铚\n銑\t铣\n銓\t铨\n銖\t铢\n銘\t铭\n銚\t铫\n銛\t铦\n銜\t衔\n銠\t铑\n銣\t铷\n銥\t铱\n" +
            "銦\t铟\n銨\t铵\n銩\t铥\n銪\t铕\n銫\t铯\n銬\t铐\n銱\t铞\n銳\t锐\n銶\t𨱇\n銷\t销\n銹\t锈\n銻\t锑\n" +
            "銼\t锉\n鋁\t铝\n鋃\t锒\n鋅\t锌\n鋇\t钡\n鋌\t铤\n鋏\t铗\n鋐\t𬭎\n鋒\t锋\n鋗\t𫓶\n鋙\t铻\n鋝\t锊\n" +
            "鋟\t锓\n鋣\t铘\n鋤\t锄\n鋥\t锃\n鋦\t锔\n鋨\t锇\n鋩\t铓\n鋪\t铺\n鋭\t锐\n鋮\t铖\n鋯\t锆\n鋰\t锂\n" +
            "鋱\t铽\n鋶\t锍\n鋸\t锯\n鋹\t𬬮\n鋼\t钢\n錀\t𬬭\n錁\t锞\n錄\t录\n錆\t锖\n錇\t锫\n錈\t锩\n錏\t铔\n" +
            "錐\t锥\n錒\t锕\n錕\t锟\n錘\t锤\n錙\t锱\n錚\t铮\n錛\t锛\n錞\t𬭚\n錟\t锬\n錠\t锭\n錡\t锜\n錢\t钱\n" +
            "錤\t𫓹\n錦\t锦\n錨\t锚\n錩\t锠\n錫\t锡\n錮\t锢\n錯\t错\n録\t录\n錳\t锰\n錶\t表\n錸\t铼\n錼\t镎\n" +
            "鍀\t锝\n鍁\t锨\n鍃\t锪\n鍅\t钫\n鍆\t钔\n鍇\t锴\n鍈\t锳\n鍊\t炼\n鍋\t锅\n鍍\t镀\n鍔\t锷\n鍘\t铡\n" +
            "鍚\t钖\n鍛\t锻\n鍠\t锽\n鍤\t锸\n鍥\t锲\n鍩\t锘\n鍬\t锹\n鍭\t𬭤\n鍰\t锾\n鍵\t键\n鍶\t锶\n鍺\t锗\n" +
            "鍼\t针\n鍾\t钟\n鎂\t镁\n鎄\t锿\n鎇\t镅\n鎊\t镑\n鎌\t镰\n鎓\t𬭩\n鎔\t镕\n鎖\t锁\n鎘\t镉\n鎚\t锤\n" +
            "鎛\t镈\n鎝\t𨱏\n鎡\t镃\n鎢\t钨\n鎣\t蓥\n鎦\t镏\n鎧\t铠\n鎩\t铩\n鎪\t锼\n鎬\t镐\n鎭\t镇\n鎮\t镇\n" +
            "鎰\t镒\n鎲\t镋\n鎳\t镍\n鎵\t镓\n鎶\t鿔\n鎸\t镌\n鎿\t镎\n鏃\t镞\n鏇\t旋\n鏈\t链\n鏌\t镆\n鏍\t镙\n" +
            "鏏\t𬭬\n鏐\t镠\n鏑\t镝\n鏗\t铿\n鏘\t锵\n鏜\t镗\n鏝\t镘\n鏞\t镛\n鏟\t铲\n鏡\t镜\n鏢\t镖\n鏤\t镂\n" +
            "鏨\t錾\n鏰\t镚\n鏵\t铧\n鏷\t镤\n鏹\t镪\n鏺\t䥽\n鏻\t𬭸\n鏽\t锈\n鐃\t铙\n鐄\t𨱑\n鐇\t𫔍\n鐋\t铴\n" +
            "鐍\t𫔎\n鐏\t𨱔\n鐐\t镣\n鐒\t铹\n鐓\t镦\n鐔\t镡\n鐘\t钟\n鐙\t镫\n鐝\t镢\n鐠\t镨\n鐥\t䦅\n鐦\t锎\n" +
            "鐧\t锏\n鐨\t镄\n鐩\t𬭼\n鐫\t镌\n鐮\t镰\n鐯\t䦃\n鐲\t镯\n鐳\t镭\n鐵\t铁\n鐶\t镮\n鐸\t铎\n鐺\t铛\n" +
            "鐽\t𫟼\n鐿\t镱\n鑄\t铸\n鑊\t镬\n鑌\t镔\n鑑\t鉴\n鑒\t鉴\n鑔\t镲\n鑕\t锧\n鑞\t镴\n鑠\t铄\n鑣\t镳\n" +
            "鑥\t镥\n鑪\t𬬻\n鑭\t镧\n鑰\t钥\n鑱\t镵\n鑲\t镶\n鑷\t镊\n鑹\t镩\n鑼\t锣\n鑽\t钻\n鑾\t銮\n鑿\t凿\n" +
            "钁\t镢\n钂\t镋\n長\t长\n門\t门\n閂\t闩\n閃\t闪\n閆\t闫\n閈\t闬\n閉\t闭\n開\t开\n閌\t闶\n閎\t闳\n" +
            "閏\t闰\n閑\t闲\n閒\t闲\n間\t间\n閔\t闵\n閘\t闸\n閡\t阂\n閣\t阁\n閤\t合\n閥\t阀\n閨\t闺\n閩\t闽\n" +
            "閫\t阃\n閬\t阆\n閭\t闾\n閱\t阅\n閲\t阅\n閶\t阊\n閹\t阉\n閻\t阎\n閼\t阏\n閽\t阍\n閾\t阈\n閿\t阌\n" +
            "闃\t阒\n闆\t板\n闇\t暗\n闈\t闱\n闉\t𬮱\n闊\t阔\n闋\t阕\n闌\t阑\n闍\t阇\n闐\t阗\n闑\t𫔶\n闒\t阘\n" +
            "闓\t闿\n闔\t阖\n闕\t阙\n闖\t闯\n關\t关\n闞\t阚\n闠\t阓\n闡\t阐\n闢\t辟\n闤\t阛\n闥\t闼\n陘\t陉\n" +
            "陝\t陕\n陞\t升\n陣\t阵\n陰\t阴\n陳\t陈\n陸\t陆\n陽\t阳\n隉\t陧\n隊\t队\n階\t阶\n隑\t𬮿\n隕\t陨\n" +
            "際\t际\n隤\t𬯎\n隨\t随\n險\t险\n隮\t𬯀\n隯\t陦\n隱\t隐\n隴\t陇\n隸\t隶\n隻\t只\n雋\t隽\n雖\t虽\n" +
            "雙\t双\n雛\t雏\n雜\t杂\n雞\t鸡\n離\t离\n難\t难\n雲\t云\n電\t电\n霑\t沾\n霢\t霡\n霧\t雾\n霽\t霁\n" +
            "靂\t雳\n靄\t霭\n靆\t叇\n靈\t灵\n靉\t叆\n靚\t靓\n靜\t静\n靝\t靔\n靦\t腼\n靨\t靥\n鞏\t巩\n鞝\t绱\n" +
            "鞦\t秋\n鞽\t鞒\n韁\t缰\n韃\t鞑\n韆\t千\n韉\t鞯\n韋\t韦\n韌\t韧\n韍\t韨\n韓\t韩\n韙\t韪\n韜\t韬\n" +
            "韝\t鞲\n韞\t韫\n韻\t韵\n響\t响\n頁\t页\n頂\t顶\n頃\t顷\n項\t项\n順\t顺\n頇\t顸\n須\t须\n頊\t顼\n" +
            "頌\t颂\n頍\t𫠆\n頎\t颀\n頏\t颃\n預\t预\n頑\t顽\n頒\t颁\n頓\t顿\n頔\t𬱖\n頗\t颇\n領\t领\n頜\t颌\n" +
            "頠\t𬱟\n頡\t颉\n頤\t颐\n頦\t颏\n頫\t𫖯\n頭\t头\n頮\t颒\n頰\t颊\n頲\t颋\n頴\t颕\n頵\t𫖳\n頷\t颔\n" +
            "頸\t颈\n頹\t颓\n頻\t频\n頽\t颓\n顆\t颗\n題\t题\n額\t额\n顎\t颚\n顏\t颜\n顒\t颙\n顓\t颛\n顔\t颜\n" +
            "顗\t𫖮\n願\t愿\n顙\t颡\n顛\t颠\n類\t类\n顢\t颟\n顥\t颢\n顧\t顾\n顫\t颤\n顬\t颥\n顯\t显\n顰\t颦\n" +
            "顱\t颅\n顳\t颞\n顴\t颧\n風\t风\n颭\t飐\n颮\t飑\n颯\t飒\n颱\t台\n颳\t刮\n颶\t飓\n颸\t飔\n颺\t飏\n" +
            "颻\t飖\n颼\t飕\n飀\t飗\n飄\t飘\n飆\t飙\n飈\t飚\n飛\t飞\n飠\t饣\n飢\t饥\n飣\t饤\n飥\t饦\n飩\t饨\n" +
            "飪\t饪\n飫\t饫\n飭\t饬\n飯\t饭\n飱\t飧\n飲\t饮\n飴\t饴\n飼\t饲\n飽\t饱\n飾\t饰\n飿\t饳\n餃\t饺\n" +
            "餄\t饸\n餅\t饼\n餈\t糍\n餉\t饷\n養\t养\n餌\t饵\n餎\t饹\n餏\t饻\n餑\t饽\n餒\t馁\n餓\t饿\n餕\t馂\n" +
            "餖\t饾\n餗\t𫗧\n餘\t余\n餚\t肴\n餛\t馄\n餜\t馃\n餞\t饯\n餡\t馅\n館\t馆\n餬\t糊\n餱\t糇\n餳\t饧\n" +
            "餵\t喂\n餶\t馉\n餷\t馇\n餸\t𩠌\n餺\t馎\n餼\t饩\n餾\t馏\n餿\t馊\n饁\t馌\n饃\t馍\n饅\t馒\n饈\t馐\n" +
            "饉\t馑\n饊\t馓\n饋\t馈\n饌\t馔\n饑\t饥\n饒\t饶\n饗\t飨\n饘\t𫗴\n饜\t餍\n饞\t馋\n饢\t馕\n馬\t马\n" +
            "馭\t驭\n馮\t冯\n馱\t驮\n馳\t驰\n馴\t驯\n馹\t驲\n馼\t𫘜\n駁\t驳\n駃\t𫘝\n駉\t𬳶\n駐\t驻\n駑\t驽\n" +
            "駒\t驹\n駓\t𬳵\n駔\t驵\n駕\t驾\n駘\t骀\n駙\t驸\n駛\t驶\n駝\t驼\n駟\t驷\n駡\t骂\n駢\t骈\n駪\t𬳽\n" +
            "駭\t骇\n駰\t骃\n駱\t骆\n駸\t骎\n駼\t𬳿\n駿\t骏\n騁\t骋\n騂\t骍\n騄\t𫘧\n騅\t骓\n騊\t𫘦\n騌\t骔\n" +
            "騍\t骒\n騎\t骑\n騏\t骐\n騑\t𬴂\n騖\t骛\n騙\t骗\n騞\t𬴃\n騠\t𫘨\n騤\t骙\n騧\t䯄\n騫\t骞\n騭\t骘\n" +
            "騮\t骝\n騰\t腾\n騱\t𫘬\n騵\t𫘪\n騶\t驺\n騷\t骚\n騸\t骟\n騾\t骡\n驀\t蓦\n驁\t骜\n驂\t骖\n驃\t骠\n" +
            "驄\t骢\n驅\t驱\n驊\t骅\n驌\t骕\n驍\t骁\n驎\t𬴊\n驏\t骣\n驕\t骄\n驗\t验\n驚\t惊\n驛\t驿\n驟\t骤\n" +
            "驢\t驴\n驤\t骧\n驥\t骥\n驦\t骦\n驪\t骊\n驫\t骉\n骯\t肮\n髏\t髅\n髒\t脏\n體\t体\n髕\t髌\n髖\t髋\n" +
            "髮\t发\n鬆\t松\n鬍\t胡\n鬚\t须\n鬢\t鬓\n鬥\t斗\n鬧\t闹\n鬨\t哄\n鬩\t阋\n鬮\t阄\n鬱\t郁\n鬹\t鬶\n" +
            "魎\t魉\n魘\t魇\n魚\t鱼\n魛\t鱽\n魟\t𫚉\n魢\t鱾\n魨\t鲀\n魯\t鲁\n魴\t鲂\n魷\t鱿\n魺\t鲄\n鮀\t𬶍\n" +
            "鮁\t鲅\n鮃\t鲆\n鮆\t𫚖\n鮈\t𬶋\n鮊\t鲌\n鮋\t鲉\n鮍\t鲏\n鮎\t鲇\n鮐\t鲐\n鮑\t鲍\n鮒\t鲋\n鮓\t鲊\n" +
            "鮚\t鲒\n鮜\t鲘\n鮝\t鲞\n鮞\t鲕\n鮟\t𩽾\n鮠\t𬶏\n鮡\t𬶐\n鮣\t䲟\n鮦\t鲖\n鮪\t鲔\n鮫\t鲛\n鮭\t鲑\n" +
            "鮮\t鲜\n鮳\t鲓\n鮶\t鲪\n鮸\t𩾃\n鮺\t鲝\n鯀\t鲧\n鯁\t鲠\n鯇\t鲩\n鯉\t鲤\n鯊\t鲨\n鯒\t鲬\n鯔\t鲻\n" +
            "鯕\t鲯\n鯖\t鲭\n鯗\t鲞\n鯛\t鲷\n鯝\t鲴\n鯡\t鲱\n鯢\t鲵\n鯤\t鲲\n鯧\t鲳\n鯨\t鲸\n鯪\t鲮\n鯫\t鲰\n" +
            "鯰\t鲶\n鯴\t鲺\n鯷\t鳀\n鯻\t𬶟\n鯽\t鲫\n鯿\t鳊\n鰁\t鳈\n鰂\t鲗\n鰃\t鳂\n鰆\t䲠\n鰈\t鲽\n鰉\t鳇\n" +
            "鰊\t𬶠\n鰌\t䲡\n鰍\t鳅\n鰏\t鲾\n鰐\t鳄\n鰒\t鳆\n鰓\t鳃\n鰛\t鳁\n鰜\t鳒\n鰟\t鳑\n鰠\t鳋\n鰣\t鲥\n" +
            "鰤\t𫚕\n鰥\t鳏\n鰧\t䲢\n鰨\t鳎\n鰩\t鳐\n鰭\t鳍\n鰮\t鳁\n鰱\t鲢\n鰲\t鳌\n鰳\t鳓\n鰵\t鳘\n鰶\t𬶭\n" +
            "鰷\t鲦\n鰹\t鲣\n鰺\t鲹\n鰻\t鳗\n鰼\t鳛\n鰾\t鳔\n鱀\t𬶨\n鱂\t鳉\n鱅\t鳙\n鱇\t𩾌\n鱈\t鳕\n鱉\t鳖\n" +
            "鱒\t鳟\n鱔\t鳝\n鱖\t鳜\n鱗\t鳞\n鱘\t鲟\n鱚\t𬶮\n鱝\t鲼\n鱟\t鲎\n鱠\t鲙\n鱣\t鳣\n鱤\t鳡\n鱧\t鳢\n" +
            "鱨\t鲿\n鱭\t鲚\n鱯\t鳠\n鱲\t𫚭\n鱷\t鳄\n鱸\t鲈\n鱺\t鲡\n鳥\t鸟\n鳧\t凫\n鳩\t鸠\n鳬\t凫\n鳲\t鸤\n" +
            "鳳\t凤\n鳴\t鸣\n鳶\t鸢\n鳾\t䴓\n鴆\t鸩\n鴇\t鸨\n鴉\t鸦\n鴒\t鸰\n鴕\t鸵\n鴛\t鸳\n鴝\t鸲\n鴞\t鸮\n" +
            "鴟\t鸱\n鴣\t鸪\n鴦\t鸯\n鴨\t鸭\n鴯\t鸸\n鴰\t鸹\n鴴\t鸻\n鴷\t䴕\n鴻\t鸿\n鴿\t鸽\n鵁\t䴔\n鵂\t鸺\n" +
            "鵃\t鸼\n鵏\t𬷕\n鵐\t鹀\n鵑\t鹃\n鵒\t鹆\n鵓\t鹁\n鵜\t鹈\n鵝\t鹅\n鵟\t𫛭\n鵠\t鹄\n鵡\t鹉\n鵪\t鹌\n" +
            "鵬\t鹏\n鵮\t鹐\n鵯\t鹎\n鵰\t雕\n鵲\t鹊\n鵷\t鹓\n鵾\t鹍\n鶄\t䴖\n鶇\t鸫\n鶉\t鹑\n鶊\t鹒\n鶓\t鹋\n" +
            "鶖\t鹙\n鶘\t鹕\n鶚\t鹗\n鶠\t𬸘\n鶡\t鹖\n鶥\t鹛\n鶩\t鹜\n鶪\t䴗\n鶬\t鸧\n鶯\t莺\n鶱\t𬸣\n鶲\t鹟\n" +
            "鶴\t鹤\n鶹\t鹠\n鶺\t鹡\n鶻\t鹘\n鶼\t鹣\n鶿\t鹚\n鷀\t鹚\n鷁\t鹢\n鷂\t鹞\n鷄\t鸡\n鷉\t䴘\n鷊\t鹝\n" +
            "鷓\t鹧\n鷖\t鹥\n鷗\t鸥\n鷙\t鸷\n鷚\t鹨\n鷟\t𬸦\n鷥\t鸶\n鷦\t鹪\n鷫\t鹔\n鷭\t𬸪\n鷯\t鹩\n鷲\t鹫\n" +
            "鷳\t鹇\n鷴\t鹇\n鷸\t鹬\n鷹\t鹰\n鷺\t鹭\n鷽\t鸴\n鸂\t㶉\n鸇\t鹯\n鸊\t䴙\n鸌\t鹱\n鸏\t鹲\n鸑\t𬸚\n" +
            "鸕\t鸬\n鸘\t鹴\n鸚\t鹦\n鸛\t鹳\n鸝\t鹂\n鸞\t鸾\n鹵\t卤\n鹹\t咸\n鹺\t鹾\n鹼\t碱\n鹽\t盐\n麗\t丽\n" +
            "麥\t麦\n麩\t麸\n麪\t面\n麫\t面\n麬\t𤿲\n麯\t曲\n麳\t𪎌\n麴\t曲\n麵\t面\n麼\t么\n麽\t么\n黃\t黄\n" +
            "黌\t黉\n點\t点\n黨\t党\n黲\t黪\n黴\t霉\n黶\t黡\n黷\t黩\n黽\t黾\n黿\t鼋\n鼂\t鼌\n鼉\t鼍\n鼕\t冬\n" +
            "鼴\t鼹\n齊\t齐\n齋\t斋\n齎\t赍\n齏\t齑\n齒\t齿\n齔\t龀\n齕\t龁\n齗\t龂\n齘\t𬹼\n齙\t龅\n齜\t龇\n" +
            "齟\t龃\n齠\t龆\n齡\t龄\n齣\t出\n齦\t龈\n齧\t啮\n齪\t龊\n齬\t龉\n齮\t𬺈\n齯\t𫠜\n齲\t龋\n齶\t腭\n" +
            "齷\t龌\n齼\t𬺓\n龍\t龙\n龎\t厐\n龐\t庞\n龑\t䶮\n龔\t龚\n龕\t龛\n龜\t龟\n鿁\t䜤\n鿓\t鿒\n𠁞\t𠀾\n" +
            "𠗣\t㓆\n𡃕\t𠴛\n𡅏\t𠲥\n𡑍\t𫭼\n𡑭\t𡋗\n𡓾\t𡋀\n𡔖\t𡍣\n𡞵\t㛟\n𡠹\t㛿\n𡢃\t㛠\n𡮉\t𡭜\n𡮣\t𡭬\n" +
            "𡳳\t𡳃\n𡻕\t岁\n𡾱\t㟜\n𢣚\t𢘝\n𢶫\t𢫞\n𢹿\t𢬦\n𣈶\t暅\n𣙎\t㭣\n𣞻\t𣘓\n𣠩\t𣞎\n𣠲\t𣑶\n𣯶\t毶\n" +
            "𣾷\t㳢\n𤁣\t𣺽\n𤅶\t𣷷\n𤓩\t𤊰\n𤪺\t㻘\n𤫩\t㻏\n𤳸\t𤳄\n𥊝\t𥅿\n𥌃\t𥅘\n𥕥\t𥐰\n𥖅\t𥐯\n𥗽\t𬒗\n" +
            "𥢢\t䅪\n𥸠\t𥮋\n𥼽\t𥹥\n𦘧\t𡳒\n𦣎\t𦟗\n𦪙\t䑽\n𧜗\t䘞\n𧜵\t䙊\n𧝞\t䘛\n𧟀\t𧝧\n𧩙\t䜥\n𧵳\t䞌\n" +
            "𧶧\t䞎\n𨊰\t䢀\n𨊸\t䢁\n𨋢\t䢂\n𨤻\t𨤰\n𨦫\t䦀\n𨧀\t𬭊\n𨧜\t䦁\n𨨏\t𬭛\n𨭆\t𬭶\n𨭎\t𬭳\n𨯅\t䥿\n" +
            "𩞯\t䭪\n𩠴\t𩠠\n𩣑\t䯃\n𩶘\t䲞\n𰻞\t𰻝\n";

        // OpenCC 的 t2s 本身不收这几个台湾常用异体，补充在这里
        private const string ExtraData =
            "妳\t你\n祢\t你\n祂\t他\n靑\t青\n著\t着\n";

        // 整词保留（繁简同形）：乾坤 / 乾隆 的「乾」读 qián，单字表会误转成「干」
        private const string KeepData =
            "乾坤\t乾坤\n乾隆\t乾隆\n";

        // 「著」在简体里也合法：这些词保留原字，不转「着」
        private static readonly string[] ZhuoKeep = { "著名", "著作", "著者", "著書", "著錄", "卓著", "顯著", "土著", "遺著", "巨著", "名著", "原著", "專著", "論著", "譯著" };

        private static readonly Dictionary<string, string> phrases = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<char, string> chars = new Dictionary<char, string>();
        private static readonly int[] lens;          // 出现过的词组长度，从长到短

        static T2S()
        {
            FillPhrase(PhraseData);
            FillPhrase(KeepData);
            FillChar(CharData);
            FillChar(ExtraData);

            int max = 0;
            foreach (string k in phrases.Keys)
                if (k.Length > max) max = k.Length;

            List<int> ls = new List<int>();
            for (int len = 2; len <= max; len++)
                if (HasLength(len)) ls.Add(len);
            ls.Sort();
            ls.Reverse();
            lens = ls.ToArray();
        }

        private static bool HasLength(int len)
        {
            foreach (string k in phrases.Keys)
                if (k.Length == len) return true;
            return false;
        }

        private static void FillPhrase(string blob)
        {
            string[] rows = blob.Split('\n');
            for (int i = 0; i < rows.Length; i++)
            {
                string r = rows[i];
                if (r.Length < 4) continue;
                int t = r.IndexOf('\t');
                if (t <= 0 || t >= r.Length - 1) continue;
                phrases[r.Substring(0, t)] = r.Substring(t + 1);
            }
        }

        private static void FillChar(string blob)
        {
            string[] rows = blob.Split('\n');
            for (int i = 0; i < rows.Length; i++)
            {
                string r = rows[i];
                if (r.Length < 3) continue;
                if (r[1] != '\t') continue;
                chars[r[0]] = r.Substring(2);
            }
        }

        // 「著」在词里的位置不一定是开头（顯著 / 卓著），按它在例外词里的下标回推起点再比
        private static bool KeepZhuo(string s, int pos)
        {
            for (int i = 0; i < ZhuoKeep.Length; i++)
            {
                string k = ZhuoKeep[i];
                int at = k.IndexOf('著');
                if (at < 0 || at > pos) continue;
                int start = pos - at;
                if (start + k.Length > s.Length) continue;
                if (string.CompareOrdinal(s, start, k, 0, k.Length) == 0) return true;
            }
            return false;
        }

        // 繁 -> 简；没命中的原样保留
        public static string Convert(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            int n = s.Length;
            StringBuilder sb = null;
            int i = 0;
            while (i < n)
            {
                string rep = null;
                int step = 1;

                for (int j = 0; j < lens.Length; j++)
                {
                    int len = lens[j];
                    if (len > n - i) continue;
                    string v;
                    if (phrases.TryGetValue(s.Substring(i, len), out v))
                    {
                        rep = v;
                        step = len;
                        break;
                    }
                }

                if (rep == null)
                {
                    char c = s[i];
                    if (!(c == '著' && KeepZhuo(s, i)))
                    {
                        string v;
                        if (chars.TryGetValue(c, out v)) rep = v;
                    }
                }

                if (sb != null)
                {
                    if (rep == null) sb.Append(s, i, step);
                    else sb.Append(rep);
                }
                else if (rep != null)
                {
                    sb = new StringBuilder(n + 8);
                    sb.Append(s, 0, i);
                    sb.Append(rep);
                }
                i += step;
            }
            return sb == null ? s : sb.ToString();
        }

        // 有繁体才要第二条；没差异就不用显示
        public static bool HasTraditional(string s)
        {
            return s != null && Convert(s) != s;
        }
    }

    internal static class LyricParser
    {
        private static Encoding gb18030;

        private static Encoding Gb18030
        {
            get
            {
                if (gb18030 == null)
                {
                    try { gb18030 = Encoding.GetEncoding(54936); }
                    catch { gb18030 = Encoding.GetEncoding(936); }
                }
                return gb18030;
            }
        }

        public static string ReadLrcFile(string audioPath)
        {
            try
            {
                if (string.IsNullOrEmpty(audioPath)) return null;
                string dir = Path.GetDirectoryName(audioPath);
                string baseName = Path.GetFileNameWithoutExtension(audioPath);
                string lrc = Path.Combine(dir, baseName + ".lrc");
                if (!File.Exists(lrc))
                {
                    // 歌词也可能统一收在同级 LRC 子文件夹里
                    lrc = Path.Combine(Path.Combine(dir, "LRC"), baseName + ".lrc");
                }
                if (!File.Exists(lrc)) return null;
                byte[] bytes = File.ReadAllBytes(lrc);
                try { return new UTF8Encoding(false, true).GetString(bytes); }
                catch { return Gb18030.GetString(bytes); }
            }
            catch { return null; }
        }

        // 读音频内嵌歌词：mp3 的 USLT/ULT、flac 的 LYRICS/UNSYNCEDLYRICS、m4a 的 ©lyr。
        // 读不到、格式不认、文件打不开，一律返回 null。
        public static string ReadEmbedded(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".mp3") return ReadEmbeddedMp3(path);
                if (ext == ".flac") return ReadEmbeddedFlac(path);
                if (ext == ".m4a" || ext == ".mp4") return ReadEmbeddedM4a(path);
            }
            catch { }
            return null;
        }

        private static string ReadEmbeddedMp3(string path)
        {
            string uslt = null;
            string txxx = null;
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    Tagger.WalkMp3Frames(fs,
                        delegate(int ver, string id) { return id == "USLT" || id == "ULT" || id == "TXXX" || id == "TXX"; },
                        delegate(int ver, string id, byte[] body, int got)
                        {
                            if (id == "USLT" || id == "ULT")
                            {
                                if (uslt != null) return;
                                string v = DecodeField(body, got, 4);   // 跳过 3 字节语言码
                                if (v.Length > 0) uslt = v;
                            }
                            else
                            {
                                if (txxx != null || got < 3) return;
                                if (!IsLyricDesc(body, got)) return;
                                string v = DecodeField(body, got, 1);
                                if (v.Length > 0) txxx = v;
                            }
                        });
                }
            }
            catch { }
            // 标准 USLT 优先，其次才认 TXXX（ffmpeg 的 -metadata lyrics 就写在这里）
            return uslt != null ? uslt : txxx;
        }

        // TXXX 的描述符是不是歌词：Clean 会在第一个 \0 截断，所以整段解出来的就是描述符本身
        private static bool IsLyricDesc(byte[] b, int got)
        {
            string desc = Tagger.TextByEncoding(b[0], b, 1, got - 1).ToUpperInvariant();
            return desc == "USLT" || desc == "ULT" || desc.IndexOf("LYRIC", StringComparison.Ordinal) >= 0;
        }

        // ID3 文本帧正文：enc + 若干前置字节 + 描述符（按编码的空字符结尾）+ 正文
        private static string DecodeField(byte[] b, int got, int pos)
        {
            if (b == null || got < pos + 1) return "";
            byte enc = b[0];
            if (enc == 1 || enc == 2)
            {
                while (pos + 1 < got)
                {
                    if (b[pos] == 0 && b[pos + 1] == 0) { pos += 2; break; }
                    pos += 2;
                }
            }
            else
            {
                int z = Array.IndexOf(b, (byte)0, pos, got - pos);
                if (z >= 0) pos = z + 1;
            }
            if (pos >= got) return "";
            string v = Tagger.TextByEncoding(enc, b, pos, got - pos);
            if (v.Length > 0 && v[0] == '\uFEFF') v = v.Substring(1);
            return v;
        }

        private static string ReadEmbeddedFlac(string path)
        {
            string text = null;
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    Tagger.WalkFlacBlocks(fs, delegate(int type, byte[] b, int got)
                    {
                        if (type != 4 || text != null) return;
                        Dictionary<string, string> cm = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        Tagger.ParseVorbisComment(b, got, cm);
                        string v;
                        if (cm.TryGetValue("LYRICS", out v) && v.Length > 0) text = v;
                        else if (cm.TryGetValue("UNSYNCEDLYRICS", out v) && v.Length > 0) text = v;
                    });
                }
            }
            catch { }
            return text;
        }

        private static string ReadEmbeddedM4a(string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    byte[] box = Tagger.FindM4aBox(fs, 0, fs.Length, "©lyr");
                    if (box == null) return null;
                    string v = Tagger.ReadM4aText(box);
                    return v.Length > 0 ? v : null;
                }
            }
            catch { return null; }
        }

        public static List<Lyric> Parse(string text)
        {
            List<Lyric> list = new List<Lyric>();
            if (string.IsNullOrEmpty(text)) return list;
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd('\r', '\n', ' ', '\t');
                if (line.Length == 0 || line[0] != '[') continue;
                int pos = 0;
                List<TimeSpan> times = new List<TimeSpan>();
                while (pos < line.Length && line[pos] == '[')
                {
                    int close = line.IndexOf(']', pos);
                    if (close < 0) break;
                    string tag = line.Substring(pos + 1, close - pos - 1);
                    TimeSpan t;
                    if (!TryParseTime(tag, out t)) break;
                    times.Add(t);
                    pos = close + 1;
                }
                if (times.Count == 0) continue;
                string content = line.Substring(pos).Trim();
                if (content.Length == 0) continue;
                for (int j = 0; j < times.Count; j++)
                    list.Add(new Lyric { Time = times[j], Text = content });
            }
            list.Sort(delegate(Lyric a, Lyric b) { return a.Time.CompareTo(b.Time); });
            return list;
        }

        // 纯文本（没有 [mm:ss.xx]）按行数均分 total 造成伪时间轴，返回 LRC 文本；
        // 行数为 0 或总时长未知（<=0）时返回 null
        public static string BuildLrc(string text, TimeSpan total)
        {
            if (string.IsNullOrEmpty(text)) return null;
            if (total <= TimeSpan.Zero) return null;
            string[] raw = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            List<string> lines = new List<string>();
            for (int i = 0; i < raw.Length; i++)
            {
                string s = raw[i].Trim();
                if (s.Length == 0) continue;
                lines.Add(s);
            }
            if (lines.Count == 0) return null;

            double step = total.TotalSeconds / lines.Count;
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                double t = step * i;
                if (t < 0) t = 0;
                int mm = (int)(t / 60.0);
                double ss = t - mm * 60.0;
                sb.Append('[').Append(mm.ToString("00", CultureInfo.InvariantCulture)).Append(':')
                  .Append(ss.ToString("00.00", CultureInfo.InvariantCulture)).Append(']')
                  .AppendLine(lines[i]);
            }
            return sb.ToString();
        }

        private static bool TryParseTime(string tag, out TimeSpan t)
        {
            t = TimeSpan.Zero;
            int colon = tag.IndexOf(':');
            if (colon <= 0) return false;
            int mm;
            if (!int.TryParse(tag.Substring(0, colon), NumberStyles.Integer, CultureInfo.InvariantCulture, out mm)) return false;
            if (mm < 0) return false;
            double sec;
            if (!double.TryParse(tag.Substring(colon + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out sec)) return false;
            if (sec < 0) return false;
            t = TimeSpan.FromSeconds(mm * 60.0 + sec);
            return true;
        }
    }

    // ------------------------------------------------------------------
    // 在线搜歌词（lrclib.net）—— 手写 JSON 解析，不引第三方库
    // ------------------------------------------------------------------
    internal sealed class LrcHit
    {
        public string TrackName = "";
        public string ArtistName = "";
        public string SyncedLyrics = "";
        public string PlainLyrics = "";
        public double Duration;
        public bool Instrumental;
    }

    internal static class LrcSearch
    {
        static LrcSearch()
        {
            // .NET 4.8 在个别机器上仍可能按 TLS 1.0 协商，补一手 TLS 1.2
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; }
            catch { }
        }

        // 命中返回 true 并给出带时间轴的 lrc 文本；err 非空表示网络/解析失败
        public static bool Find(string title, string artist, TimeSpan length, bool hasLength, out string lrc, out string err, out string diag)
        {
            lrc = null;
            err = null;
            diag = "";

            string nt = NKey(title);
            string na = NKey(artist);
            if (nt.Length == 0) { diag = "这首歌没有歌名"; return false; }

            // 先按「歌名 歌手」搜，空手再只按歌名搜：有些库对多个词要求全部命中
            List<string> queries = new List<string>();
            string q1 = (title + " " + artist).Trim();
            queries.Add(q1);
            if (Norm(q1) != nt) queries.Add(title.Trim());

            LrcHit best = null;
            LrcHit fallback = null;
            string sample = "";
            int bestScore = int.MinValue;
            int hitsTotal = 0;
            for (int qi = 0; qi < queries.Count; qi++)
            {
                List<LrcHit> hits;
                try
                {
                    string body = GetText("https://lrclib.net/api/search?q=" + Uri.EscapeDataString(queries[qi]));
                    hits = ParseHits(body);
                }
                catch (Exception ex)
                {
                    err = ex.Message;
                    diag = "第 " + (qi + 1) + " 次请求没成";
                    return false;
                }
                hitsTotal += hits.Count;
                for (int i = 0; i < hits.Count; i++)
                {
                    LrcHit h = hits[i];
                    if (h.Instrumental) continue;
                    if (h.SyncedLyrics.Length == 0 && h.PlainLyrics.Length == 0) continue;
                    if (sample.Length == 0) sample = h.TrackName;
                    // 标题先繁转简再比，免得「等你下課」对不上「等你下课」
                    string hnt = NKey(h.TrackName);
                    if (hnt.Length == 0) continue;
                    if (fallback == null) fallback = h;
                    // 歌名互为包含关系才算命中
                    if (hnt.IndexOf(nt, StringComparison.Ordinal) < 0 && nt.IndexOf(hnt, StringComparison.Ordinal) < 0) continue;

                    int score = 2;
                    if (hnt == nt) score += 2;                       // 歌名完全一致
                    string hna = NKey(h.ArtistName);
                    if (na.Length > 0 && hna.Length > 0 &&
                        (hna.IndexOf(na, StringComparison.Ordinal) >= 0 || na.IndexOf(hna, StringComparison.Ordinal) >= 0))
                        score += 2;                                   // 歌手对得上
                    if (hasLength && h.Duration > 0)
                    {
                        double d = Math.Abs(h.Duration - length.TotalSeconds);
                        if (d <= 5) score += 2;                       // 时长接近，优先
                        else if (d > 20) score -= 1;                  // 差太远，降权
                    }
                    if (score > bestScore) { bestScore = score; best = h; }
                }
                if (best != null) break;
            }
            diag = "接口共返回 " + hitsTotal + " 条";
            if (sample.Length > 0) diag += "，第一条「" + sample + "」";
            if (best == null && fallback != null)
            {
                // 标题一个都对不上时，退一步用库里排第一的那条，总比没有强
                best = fallback;
                diag += "，按第一条取用";
            }
            if (best == null) { diag += "，没有可用结果"; return false; }

            if (best.SyncedLyrics.Length > 0 && best.SyncedLyrics.IndexOf('[') >= 0)
            {
                lrc = best.SyncedLyrics;
            }
            else if (best.PlainLyrics.Length > 0)
            {
                TimeSpan total = hasLength ? length : TimeSpan.FromSeconds(best.Duration);
                lrc = LyricParser.BuildLrc(best.PlainLyrics, total);
            }
            if (string.IsNullOrEmpty(lrc)) return false;
            lrc = lrc.Replace("\r\n", "\n").TrimEnd() + "\n";
            return true;
        }

        // ------------------------------------------------------------------
        // 二级来源：QQ 音乐（lrclib 空手时再问一次）
        //   搜：https://c.y.qq.com/soso/fcgi-bin/client_search_cp?format=json&n=10&w=歌名 歌手
        //   词：https://u.y.qq.com/cgi-bin/musicu.fcg?format=json&data=<PlayLyricInfo>
        //       返回的 lyric 是 base64，解出来就是带 [mm:ss.xx] 的标准 LRC
        // ------------------------------------------------------------------
        public static bool FindQQ(string title, string artist, TimeSpan length, bool hasLength, out string lrc, out string err, out string diag)
        {
            lrc = null;
            err = null;
            diag = "";

            string nt = NKey(title);
            if (nt.Length == 0) { diag = "这首歌没有歌名"; return false; }
            string na = NKey(artist);

            string q = (title + " " + (artist == null ? "" : artist)).Trim();
            string json;
            try
            {
                json = GetText("https://c.y.qq.com/soso/fcgi-bin/client_search_cp?format=json&n=10&w=" + Uri.EscapeDataString(q));
            }
            catch (Exception ex) { err = "QQ 音乐连不上：" + ex.Message; return false; }
            if (string.IsNullOrEmpty(json)) { err = "QQ 音乐没有回应"; return false; }

            List<object> songs = null;
            try
            {
                Dictionary<string, object> top = new JsonReader(json).ReadValue() as Dictionary<string, object>;
                Dictionary<string, object> data = Val(top, "data") as Dictionary<string, object>;
                Dictionary<string, object> song = data == null ? null : Val(data, "song") as Dictionary<string, object>;
                if (song != null) songs = Val(song, "list") as List<object>;
            }
            catch { }
            if (songs == null || songs.Count == 0) { diag = "QQ 音乐没有结果"; return false; }

            string bestMid = null;
            string bestName = "";
            long bestId = 0;
            int bestScore = int.MinValue;
            string sample = "";
            for (int i = 0; i < songs.Count; i++)
            {
                Dictionary<string, object> o = songs[i] as Dictionary<string, object>;
                if (o == null) continue;
                string mid = Str(o, "songmid");
                if (mid.Length == 0) continue;
                string name = Str(o, "songname");
                if (sample.Length == 0) sample = name;
                string hnt = NKey(name);
                if (hnt.Length == 0) continue;
                if (hnt.IndexOf(nt, StringComparison.Ordinal) < 0 && nt.IndexOf(hnt, StringComparison.Ordinal) < 0) continue;

                int score = 2;
                if (hnt == nt) score += 2;

                string singers = "";
                List<object> sarr = Val(o, "singer") as List<object>;
                if (sarr != null)
                {
                    for (int k = 0; k < sarr.Count; k++)
                    {
                        Dictionary<string, object> so = sarr[k] as Dictionary<string, object>;
                        if (so == null) continue;
                        string nm = Str(so, "name");
                        if (nm.Length == 0) continue;
                        singers += (singers.Length == 0 ? "" : "/") + nm;
                    }
                }
                string hna = NKey(singers);
                if (na.Length > 0 && hna.Length > 0 &&
                    (hna.IndexOf(na, StringComparison.Ordinal) >= 0 || na.IndexOf(hna, StringComparison.Ordinal) >= 0))
                    score += 2;

                double dur = Num(o, "interval");            // 秒
                if (hasLength && dur > 0)
                {
                    double d = Math.Abs(dur - length.TotalSeconds);
                    if (d <= 5) score += 2;
                    else if (d > 20) score -= 1;
                }
                if (score > bestScore) { bestScore = score; bestMid = mid; bestName = name; bestId = (long)Num(o, "songid"); }
            }
            if (bestMid == null) { diag = "QQ 音乐 " + songs.Count + " 条，没有歌名对得上的"; return false; }

            string payload = "{\"req_0\":{\"module\":\"music.musichallSong.PlayLyricInfo\",\"method\":\"GetPlayLyricInfo\",\"param\":{\"songMID\":\""
                           + bestMid + "\",\"songID\":" + bestId + "}}}";
            string body;
            try
            {
                body = GetText("https://u.y.qq.com/cgi-bin/musicu.fcg?format=json&data=" + Uri.EscapeDataString(payload));
            }
            catch (Exception ex) { err = "QQ 音乐取歌词失败：" + ex.Message; return false; }

            string b64 = "";
            try
            {
                Dictionary<string, object> top = new JsonReader(body).ReadValue() as Dictionary<string, object>;
                Dictionary<string, object> r0 = Val(top, "req_0") as Dictionary<string, object>;
                Dictionary<string, object> d = r0 == null ? null : Val(r0, "data") as Dictionary<string, object>;
                if (d != null) b64 = Str(d, "lyric");
            }
            catch { }

            if (b64.Length == 0) { diag = "QQ 音乐「" + bestName + "」没有歌词"; return false; }
            try { lrc = new UTF8Encoding(false).GetString(Convert.FromBase64String(b64)); }
            catch (Exception ex) { err = "QQ 音乐的歌词解不开：" + ex.Message; return false; }

            if (string.IsNullOrEmpty(lrc) || lrc.IndexOf('[') < 0)
            {
                lrc = null;
                diag = "QQ 音乐「" + bestName + "」的歌词没有时间轴";
                return false;
            }
            lrc = lrc.Replace("\r\n", "\n").TrimEnd() + "\n";
            diag = "QQ 音乐取用「" + bestName + "」";
            return true;
        }

        // 两级回退：先问 lrclib，空手了再去 QQ 音乐
        public static bool FindAny(string title, string artist, TimeSpan length, bool hasLength, out string lrc, out string err, out string diag)
        {
            if (Find(title, artist, length, hasLength, out lrc, out err, out diag))
            {
                if (diag.Length > 0) diag = "lrclib " + diag;
                return true;
            }
            string first = diag;
            string lrc2 = null, err2 = null, diag2 = "";
            bool ok2;
            try { ok2 = FindQQ(title, artist, length, hasLength, out lrc2, out err2, out diag2); }
            catch (Exception ex) { ok2 = false; err2 = "QQ 音乐：" + ex.Message; }
            if (ok2)
            {
                lrc = lrc2;
                diag = (first.Length > 0 ? first + "；" : "") + diag2;
                return true;
            }
            if (err == null && err2 != null) err = err2;
            string tail = diag2.Length > 0 ? diag2 : (err2 == null ? "" : err2);
            diag = (first.Length > 0 ? first + "；" : "") + tail;
            return false;
        }

        private static object Val(Dictionary<string, object> o, string key)
        {
            if (o == null) return null;
            object v;
            return o.TryGetValue(key, out v) ? v : null;
        }

        // 去空格、去中英文标点、转小写
        private static string Norm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c)) continue;
                if (char.IsPunctuation(c) || char.IsSymbol(c)) continue;
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        // 比较用的键：先繁转简，再去标点空白（重复歌检测也用它）
        internal static string NKey(string s)
        {
            return Norm(T2S.Convert(s));
        }

        private static string GetText(string url)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "WhalePlayer/1.0";
            req.Method = "GET";
            req.Accept = "application/json";
            req.Timeout = 20000;
            req.ReadWriteTimeout = 20000;
            req.AllowAutoRedirect = true;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                using (Stream st = resp.GetResponseStream())
                {
                    if (st == null) return "";
                    using (StreamReader sr = new StreamReader(st, new UTF8Encoding(false)))
                        return sr.ReadToEnd();
                }
            }
        }

        // ------------------------------------------------------------------
        // 封面搜索：iTunes Search API
        //   搜：https://itunes.apple.com/search?term=歌手 歌名&entity=song&limit=5&country=tw
        //   命中条件：歌名互为包含（去括号版也比一次）+ 歌手对得上 + 时长差 ≤ 5 秒
        // ------------------------------------------------------------------
        public static bool FindCover(string title, string artist, TimeSpan length, bool hasLength, out string url)
        {
            url = null;
            if (string.IsNullOrEmpty(title)) return false;
            if (NKey(title).Length == 0) return false;
            string q = ((artist ?? "") + " " + title).Trim();
            string json;
            try
            {
                json = GetText("https://itunes.apple.com/search?term=" + Uri.EscapeDataString(q)
                               + "&entity=song&limit=5&country=tw");
            }
            catch { return false; }
            if (string.IsNullOrEmpty(json)) return false;

            Dictionary<string, object> top;
            List<object> res = null;
            try
            {
                top = new JsonReader(json).ReadValue() as Dictionary<string, object>;
                if (top == null) return false;
                object rv;
                if (top.TryGetValue("results", out rv)) res = rv as List<object>;
            }
            catch { return false; }
            if (res == null || res.Count == 0) return false;

            string na = NKey(artist);
            for (int i = 0; i < res.Count; i++)
            {
                Dictionary<string, object> h = res[i] as Dictionary<string, object>;
                if (h == null) continue;
                if (!MatchName(Str(h, "trackName"), title)) continue;
                string hna = NKey(Str(h, "artistName"));
                if (na.Length > 0 && hna.Length > 0 && !MatchName(hna, na)) continue;
                double ms = Num(h, "trackTimeMillis");
                if (hasLength)
                {
                    if (ms <= 0) continue;                                  // 给不了时长就不采用，宁可没有也别贴错
                    if (Math.Abs(ms / 1000.0 - length.TotalSeconds) > 5) continue;
                }
                string art = Str(h, "artworkUrl100");
                if (art.Length == 0) continue;
                string big = Regex.Replace(art, @"/\d+x\d+bb\.(jpg|png|jpeg)", "/600x600bb.jpg", RegexOptions.IgnoreCase);
                if (string.IsNullOrEmpty(big)) continue;
                url = big;
                return true;
            }
            return false;
        }

        // 互为包含就算同一首；原样比不过，再去掉括号尾巴比一次（Live / Remastered / feat.）
        private static bool MatchName(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            string[] fa = new string[] { NKey(a), NKey(StripParen(a)) };
            string[] fb = new string[] { NKey(b), NKey(StripParen(b)) };
            for (int i = 0; i < fa.Length; i++)
            {
                if (fa[i].Length == 0) continue;
                for (int j = 0; j < fb.Length; j++)
                {
                    if (fb[j].Length == 0) continue;
                    if (fa[i].IndexOf(fb[j], StringComparison.Ordinal) >= 0) return true;
                    if (fb[j].IndexOf(fa[i], StringComparison.Ordinal) >= 0) return true;
                }
            }
            return false;
        }

        // 去掉 (Live)、（feat. XXX）、[Remastered] 这类括号内容
        private static string StripParen(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            int depth = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '(' || c == '（' || c == '[' || c == '【') { depth++; continue; }
                if (c == ')' || c == '）' || c == ']' || c == '】') { if (depth > 0) depth--; continue; }
                if (depth == 0) sb.Append(c);
            }
            return sb.ToString();
        }

        // GetText 只返字符串，图片要自己拿字节；不是 jpg/png 的当失败扔掉
        public static byte[] GetBytes(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "WhalePlayer/1.0";
            req.Method = "GET";
            req.Timeout = 20000;
            req.ReadWriteTimeout = 20000;
            req.AllowAutoRedirect = true;
            req.ServicePoint.Expect100Continue = false;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            using (WebResponse resp = req.GetResponse())
            {
                using (Stream s = resp.GetResponseStream())
                {
                    if (s == null) return null;
                    using (MemoryStream ms = new MemoryStream())
                    {
                        byte[] buf = new byte[16384];
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                        byte[] b = ms.ToArray();
                        if (b.Length < 1024) return null;
                        bool jpg = b[0] == 0xFF && b[1] == 0xD8;
                        bool png = b[0] == 0x89 && b[1] == 0x50;
                        return (jpg || png) ? b : null;
                    }
                }
            }
        }

        private static List<LrcHit> ParseHits(string json)
        {
            List<LrcHit> list = new List<LrcHit>();
            if (string.IsNullOrEmpty(json)) return list;
            List<object> arr = new JsonReader(json).ReadValue() as List<object>;
            if (arr == null) return list;
            for (int i = 0; i < arr.Count; i++)
            {
                Dictionary<string, object> o = arr[i] as Dictionary<string, object>;
                if (o == null) continue;
                LrcHit h = new LrcHit();
                h.TrackName = Str(o, "trackName");
                h.ArtistName = Str(o, "artistName");
                h.SyncedLyrics = Str(o, "syncedLyrics");
                h.PlainLyrics = Str(o, "plainLyrics");
                h.Duration = Num(o, "duration");
                h.Instrumental = Bool(o, "instrumental");
                list.Add(h);
            }
            return list;
        }

        private static string Str(Dictionary<string, object> o, string key)
        {
            object v;
            if (!o.TryGetValue(key, out v)) return "";
            string s = v as string;
            return s == null ? "" : s;
        }

        private static double Num(Dictionary<string, object> o, string key)
        {
            object v;
            if (!o.TryGetValue(key, out v) || !(v is double)) return 0;
            return (double)v;
        }

        private static bool Bool(Dictionary<string, object> o, string key)
        {
            object v;
            if (!o.TryGetValue(key, out v)) return false;
            return v is bool && (bool)v;
        }

        // 够用就好的 JSON 读器：对象 → Dictionary<string,object>，数组 → List<object>，
        // 数字 → double，其余 string / bool / null
        private sealed class JsonReader
        {
            private readonly string s;
            private int i;

            public JsonReader(string text)
            {
                s = text == null ? "" : text;
                i = 0;
            }

            public object ReadValue()
            {
                return Read(0);
            }

            private object Read(int depth)
            {
                if (depth > 32) throw new FormatException("JSON 嵌套过深");
                Skip();
                if (i >= s.Length) throw new FormatException("JSON 不完整");
                char c = s[i];
                if (c == '{') return ReadObject(depth);
                if (c == '[') return ReadArray(depth);
                if (c == '"') return ReadString();
                if (Match("true")) return true;
                if (Match("false")) return false;
                if (Match("null")) return null;
                return ReadNumber();
            }

            private Dictionary<string, object> ReadObject(int depth)
            {
                Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal);
                i++; // {
                Skip();
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (i < s.Length)
                {
                    Skip();
                    if (i >= s.Length || s[i] != '"') throw new FormatException("JSON 键不是字符串");
                    string k = ReadString();
                    Skip();
                    if (i >= s.Length || s[i] != ':') throw new FormatException("JSON 缺冒号");
                    i++;
                    d[k] = Read(depth + 1);
                    Skip();
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == '}') { i++; return d; }
                    throw new FormatException("JSON 对象没闭合");
                }
                throw new FormatException("JSON 对象没闭合");
            }

            private List<object> ReadArray(int depth)
            {
                List<object> a = new List<object>();
                i++; // [
                Skip();
                if (i < s.Length && s[i] == ']') { i++; return a; }
                while (i < s.Length)
                {
                    a.Add(Read(depth + 1));
                    Skip();
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == ']') { i++; return a; }
                    throw new FormatException("JSON 数组没闭合");
                }
                throw new FormatException("JSON 数组没闭合");
            }

            private string ReadString()
            {
                i++; // "
                StringBuilder sb = new StringBuilder();
                while (i < s.Length)
                {
                    char c = s[i++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (i >= s.Length) break;
                    char e = s[i++];
                    if (e == '"') sb.Append('"');
                    else if (e == '\\') sb.Append('\\');
                    else if (e == '/') sb.Append('/');
                    else if (e == 'b') sb.Append('\b');
                    else if (e == 'f') sb.Append('\f');
                    else if (e == 'n') sb.Append('\n');
                    else if (e == 'r') sb.Append('\r');
                    else if (e == 't') sb.Append('\t');
                    else if (e == 'u')
                    {
                        if (i + 4 > s.Length) break;
                        int cp;
                        if (!int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out cp)) break;
                        sb.Append((char)cp);
                        i += 4;
                    }
                    else sb.Append(e);
                }
                throw new FormatException("JSON 字符串没闭合");
            }

            private double ReadNumber()
            {
                int st = i;
                while (i < s.Length)
                {
                    char c = s[i];
                    if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E') i++;
                    else break;
                }
                if (i == st) throw new FormatException("JSON 值不认识");
                double d;
                if (!double.TryParse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                    throw new FormatException("JSON 数字坏了");
                return d;
            }

            private bool Match(string word)
            {
                if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) return false;
                i += word.Length;
                return true;
            }

            private void Skip()
            {
                while (i < s.Length)
                {
                    char c = s[i];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') { i++; continue; }
                    break;
                }
            }
        }
    }

    // ------------------------------------------------------------------
    // 主窗口
    // ------------------------------------------------------------------
    public class MainWindow : Window
    {
        private readonly MediaPlayer player = new MediaPlayer();
        private readonly ObservableCollection<Track> view = new ObservableCollection<Track>();
        private readonly List<Track> all = new List<Track>();
        private readonly HashSet<string> folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Random rnd = new Random();

        private DispatcherTimer timer;
        private ListView list;
        private GridView gv;
        private TextBox search;
        private TextBlock libText;
        private TextBlock curTime;
        private TextBlock totalTime;
        private TextBlock nowText;
        private TextBlock statText;           // 状态行右端那块统计（曲数 / 过滤后首数）
        private TextBlock npTitle;            // 播放条左边的歌名 / 歌手
        private TextBlock npArtist;
        private TextBlock volText;
        private StackPanel emptyHint;         // 空状态整块（大 ♪ + 两行小字）
        private TextBlock emptyMsg;           // 第一行：说清楚现在是空的什么
        private TextBlock emptySub;           // 第二行：怎么加歌（只在空库时给）
        private Grid histBar;                 // 历史视图顶上那条：小字 + 清空按钮
        private TextBlock histHint;
        private Grid heatPanel;               // 第二十轮：听歌热力图整块（和列表抢同两行）
        private Grid heatHost;
        private Canvas heatMonth;             // 月份那行
        private Canvas heatCanvas;            // 格子画在这儿
        private StackPanel heatLegend;        // 底部图例
        private TextBlock heatHint;           // 顶部小字：一共听了多久 / 有记录多少天
        private TextBlock heatEmpty;
        private DispatcherTimer heatTimer;    // 拉伸窗口时合并重画
        private TextBlock watermark;
        private Slider progSlider;
        private Slider volSlider;
        private Button playBtn;
        private Button modeBtn;
        private ScrollViewer lyricsScroll;
        private StackPanel lyricsStack;
        private List<Lyric> lyrics;
        private readonly List<TextBlock> lyricBlocks = new List<TextBlock>();
        private int curLyricIdx = -1;
        private int nextOrder;
        private List<string> savedOrder;
        private bool orderPending;
        private List<string> pendingPlaylistOrder;    // 打开 m3u 后要按它重排的路径；null = 没有
        private string playlistNote;                  // 打开 m3u 时的附加提示，等 Merge 报完数再贴上去
        private Track dragSource;
        private Point dragStart;
        private bool dragArmed;
        private Image coverImg;
        private TextBlock coverPlaceholder;
        private byte[] coverBytes;
        private bool autoCover = true;        // 没封面时去 iTunes 搜一次
        private bool coverSearching;          // 一次只跑一个，切歌快了不堆请求

        private Track current;
        private int mode = 1;
        private bool playing;
        private bool wantPlay;
        private bool dragSeek;
        private bool switching;

        // 表头排序：空 = 按入库顺序（Order），否则按列排
        private string sortField = "";
        private bool sortAsc = true;

        // 视图：0 歌曲 1 专辑 2 歌手 3 我喜欢 4 最近 5 我的听歌历史 6 听歌热力图；1/2 是墙，其余还是列表只是换了过滤
        private const int VkSongs = 0, VkAlbum = 1, VkArtist = 2, VkFav = 3, VkRecent = 4, VkHistory = 5, VkHeat = 6;
        private int viewKind = VkSongs;
        private bool albumMode;               // 墙上显示中（专辑 / 歌手都是墙）
        private string albumFilter;           // 专辑钻取（null = 不过滤，"" = 未知专辑组）
        private string artistFilter;          // 歌手钻取，跟 albumFilter 互斥
        private bool favFilter;               // 「我喜欢」视图
        private bool recentFilter;            // 「最近」视图
        private bool historyFilter;           // 「我的听歌历史」视图
        private ScrollViewer albumPanel;
        private WrapPanel albumWall;
        private readonly Dictionary<string, Image> artistCoverSlots = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);

        // 收藏：cfg 里一行一首，内存里用一个集合兜着
        private readonly HashSet<string> favSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 最近播放：最多 200 条，新的在前
        private sealed class RecentItem
        {
            public DateTime Time;
            public string Path;
            public int Seconds = -1;      // 第十九轮：这一遍听了多少秒；-1 = 不知道（旧 cfg / 没听完就崩）
        }

        private readonly List<RecentItem> recent = new List<RecentItem>();
        private const int RecentMax = 200;

        // 第十九轮：这一遍实际听了多久。暂停停表、继续累加；切歌 / 单曲循环 / 退出时结算进那条历史
        private sealed class PlaySession
        {
            public RecentItem Item;      // 这条历史（RecordHistory 插的那条）
            public DateTime RunStart;    // 本段起跑时刻
            public double Accum;         // 已经累计的秒
            public bool Counting;        // 在放 = true
        }

        private PlaySession session;

        // 第十八轮：听歌历史（流水）——每放一次一条，不去重，时间到秒
        // 第二十轮：300 → 5000（热力图要看一年，300 条撑不满），一条 60~100 字节，满额约 400KB
        private readonly List<RecentItem> history = new List<RecentItem>();
        private const int HistoryMax = 5000;
        private const int MaxListenSeconds = 12 * 3600;      // 一边挂着睡一晚也不记成 8 小时

        // 第二十轮：热力图一天一格，这个只在本轮汇总时用
        private sealed class HeatDay
        {
            public DateTime Day;     // 零点
            public int Count;        // 当天播了几次
            public long Seconds;     // 当天已知时长之和（未知的不加）
            public int Unknown;      // 当天有几条秒数是 -1
        }

        // 汇总：history → 一天一条，按日期升序；顺带算合计时长和天数，画图时不再遍历
        private long heatTotalSec;
        private SortedDictionary<DateTime, HeatDay> CollectHeatDays()
        {
            SortedDictionary<DateTime, HeatDay> map = new SortedDictionary<DateTime, HeatDay>();
            heatTotalSec = 0;
            for (int i = 0; i < history.Count; i++)
            {
                RecentItem h = history[i];
                DateTime d = h.Time.Date;
                HeatDay hd;
                if (!map.TryGetValue(d, out hd))
                {
                    hd = new HeatDay();
                    hd.Day = d;
                    map[d] = hd;
                }
                hd.Count++;
                if (h.Seconds >= 0)
                {
                    hd.Seconds += h.Seconds;
                    heatTotalSec += h.Seconds;
                }
                else hd.Unknown++;
            }
            return map;
        }

        // 有记录的天数（同一首放多遍只算一天）
        private int HeatDayCount()
        {
            SortedDictionary<DateTime, HeatDay> m = CollectHeatDays();
            return m.Count;
        }

        // 历史视图的一行：库里的 Track 浅拷一份，带上这一条自己的时间（同一首歌出现多次各带各的）
        private sealed class HistoryRow : Track
        {
            public string TimeText { get; set; }
            public int Seconds { get; set; }          // 这一遍听了多少秒；-1 = 不知道
            public string ListenText { get; set; }    // 「听了」那一列：0:42 / 1:05:12 / —

            public static HistoryRow Make(Track src, DateTime when, int seconds)
            {
                HistoryRow r = new HistoryRow();
                r.FilePath = src.FilePath;
                r.Title = src.Title;
                r.Artist = src.Artist;
                r.Album = src.Album;
                r.Order = src.Order;
                r.SampleRate = src.SampleRate;
                r.Fav = src.Fav;
                if (src.HasLength) r.SetLength(src.Length);
                r.RecentTicks = when.Ticks;
                r.RecentText = when.ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                r.TimeText = r.RecentText;
                r.Seconds = seconds;
                r.ListenText = FmtListen(seconds);
                return r;
            }
        }

        // 「听了」列的写法：0:42 / 12:35 / 1:05:12；不知道就是破折号
        private static string FmtListen(int sec)
        {
            if (sec < 0) return "—";
            int m = sec / 60;
            int s = sec % 60;
            int h = m / 60;
            if (h > 0)
                return h.ToString(CultureInfo.InvariantCulture) + ":" +
                       (m % 60).ToString("00", CultureInfo.InvariantCulture) + ":" +
                       s.ToString("00", CultureInfo.InvariantCulture);
            return m.ToString(CultureInfo.InvariantCulture) + ":" + s.ToString("00", CultureInfo.InvariantCulture);
        }

        // 合计的写法：45s / 12m / 3h 12m（单位用英文）
        private static string FmtTotal(long sec)
        {
            if (sec < 0) sec = 0;
            if (sec < 60) return sec.ToString(CultureInfo.InvariantCulture) + "s";
            long mins = sec / 60;
            if (mins < 60) return mins.ToString(CultureInfo.InvariantCulture) + "m";
            long h = mins / 60;
            long m = mins % 60;
            return m == 0
                ? h.ToString(CultureInfo.InvariantCulture) + "h"
                : h.ToString(CultureInfo.InvariantCulture) + "h " + m.ToString(CultureInfo.InvariantCulture) + "m";
        }

        // 第十七轮：下一首播放（插队）。只在内存里排队，关程序就清空，不写 cfg
        private readonly List<Track> queue = new List<Track>();

        // 第十八轮：播放统计不再单独开文件，一律从 history（whale.cfg 里的 hist=）算
        public sealed class StatRow
        {
            public int Count { get; set; }
            public string Label { get; set; }
        }

        // 播不了就转一份：cfg autoconvert / ffmpeg 两个新键
        private bool autoConvert = true;                                   // cfg autoconvert=1
        private string ffmpegCfg = "";                                     // cfg ffmpeg=，用户在设置里选的路径
        private static string ffmpegFound;                                 // 探测结果缓存（null = 还没找过）
        private static bool ffmpegProbed;                                  // 找过一回就记住，包括「没找到」
        private readonly HashSet<string> converting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 正在转的，挡并发
        private string playOverride;                                       // 这一次 Open 用缓存文件，不动 Track.FilePath
        private bool openFromCache;                                        // 这次播的是转换产物（失败后别再转一遍）
        private bool mediaOpened;                                          // 这次 Open 已经真的出声了

        // 第十七轮：音量归一化（每首单独算增益，扫完缓存在 gain.dat）
        private sealed class GainEntry
        {
            public long Size;      // 文件字节数
            public long Ticks;     // LastWriteTimeUtc.Ticks
            public double Gain;    // dB
        }

        private readonly Dictionary<string, GainEntry> gainCache = new Dictionary<string, GainEntry>(StringComparer.OrdinalIgnoreCase);
        private bool gainLoaded;                        // gain.dat 读一次就够了
        private bool normalizeOn = true;                // cfg normalize=1
        private bool gainScanning;                      // 扫描中，按钮禁用，别开两条
        private Button gainScanBtn;


        // 列：5 列（标题 / 歌手 / 专辑（最近视图换成时间）/ 时长 / ♥）
        private string[] colHeaders = new string[0];
        private string[] colFields = new string[0];
        private bool histCols;                    // 当前是历史视图那套列（第 5 列是时长，不是 ♥）
        private readonly Dictionary<string, Image> albumCoverSlots = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);  // 专辑名 → 墙上的 Image，批量搜到图只换这一块

        // 批量搜封面：一次只跑一个后台线程，队列里放路径，作业数据入队时拷好
        private Button coverBatchBtn;
        private bool coverBatchRunning;
        private bool coverBatchCancel;
        private readonly Queue<string> coverBatchQueue = new Queue<string>();
        private readonly object coverBatchLock = new object();
        private readonly Dictionary<string, CoverJob> coverBatchJobs = new Dictionary<string, CoverJob>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> coverBatchQueued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 这一轮排过的路径，重复点不重排
        private readonly HashSet<string> coverBatchAlbumDone = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // 已经搜到图的专辑 key
        private int coverBatchTotal;
        private int coverBatchDone;
        private int coverBatchHit;
        private int coverBatchMiss;
        private int coverBatchSkip;
        private readonly List<string> coverBatchMissNames = new List<string>();   // 没找到的名字，结束时报出来

        // 批量搜歌词：跟封面那套各走各的，互不打断
        private bool lyricBatchRunning;
        private bool lyricBatchCancel;
        private readonly Queue<Track> lyricBatchQueue = new Queue<Track>();
        private Button lyricBatchBtn;
        private int lyricBatchTotal;
        private int lyricBatchDone;

        // 托盘
        private System.Windows.Forms.NotifyIcon tray;
        private System.Windows.Forms.ContextMenuStrip trayMenu;
        private System.Windows.Forms.ToolStripMenuItem trayPlayItem;
        private System.Windows.Forms.ToolStripMenuItem trayTrayItem;
        private System.Windows.Forms.ToolStripMenuItem trayAssocItem;
        private System.Windows.Forms.ToolStripMenuItem trayWatchItem;     // 监视文件夹变化
        private System.Windows.Forms.ToolStripMenuItem trayDeskItem;      // 桌面歌词
        private System.Windows.Forms.ToolStripMenuItem trayAutoRunItem;   // 开机自启
        private System.Drawing.Icon trayIcon;
        private bool trayIconOwned;
        private bool trayEnabled = true;      // 默认开：做了就是要用
        private bool quitting;                // 真退出（托盘「退出」）才置 true
        private string pendingPlay;           // 命令行带上来的文件，等入库后自动放第一首

        // ---------- 第十一轮新增 ----------
        private double speed = 1.0;           // 倍速（0.5~2.0）
        private Button speedBtn;              // 倍速按钮
        private Button sleepBtn;              // 定时按钮
        private DateTime? sleepAt;            // 睡眠定时到点时间；null = 没定时
        private Grid host;                    // 列表 + 分隔条 + 歌词 三列
        private Border lyricPanel;            // 歌词面板（拖宽 + 记忆）
        private double lyricWidth = 250;      // 歌词面板宽度记忆
        private Button miniBtn;               // 迷你模式切换按钮
        private bool mini;                    // 是否迷你模式
        private double restoreHeight = 680;   // 迷你前的还原高度
        private double chromeH;               // 窗口非客户区高度（标题栏），Loaded 时量
        private double barH = 96;             // 播放条实际高度，Loaded 时量
        private Grid root;                    // 右区根布局（迷你模式改行高用）
        private Grid shell;                   // 外层：左栏 + 右区（迷你模式收起左栏）
        private Border sideBar;               // 左栏整块
        private Border top;                   // 顶栏
        private Border bottom;                // 播放条

        // ---------- 第十四轮：左栏 ----------
        // 一行左栏项：视图项用 Kind，文件夹项用 Folder，两者互斥
        private sealed class SideRow
        {
            public Border Root;
            public Border Bar;                // 选中时左边那条 3×18 竖条
            public TextBlock Label;
            public TextBlock Count;
            public int Kind = -1;             // 0-4 = 五个视图；-1 = 文件夹项
            public string Folder;             // 文件夹全路径
            public bool Hover;
        }

        private readonly List<SideRow> navItems = new List<SideRow>();      // 五个视图 + 所有文件夹行，统一刷选中态
        private StackPanel folderStack;       // 文件夹行都挂这（目录变了整块重建）
        private StackPanel sideNavStack;      // 视图行挂这（只建一次）
        private TextBlock sideStat;           // 品牌下面那行统计（就是 libText）
        private string folderFilter;          // 文件夹钻取（null = 不过滤），跟 albumFilter 一个写法
        private MenuItem miAutoCoverField;    // 右键菜单里那颗「自动搜索封面」，设置窗口要同步它
        private string resumePath;            // 上次播放的路径（cfg lastpath）
        private double resumePos;             // 上次播放位置（cfg lastpos）
        private Track resumeTrack;            // 恢复用的曲目（只补一次）
        private double pendingSeek = -1;      // MediaOpened 后要跳到的位置；-1 = 不用跳
        private bool colCustom;               // 用户拖过列宽
        private double[] colWidths = new double[5];   // 五列宽度记忆（最后一列 ♥ 固定 34）
        private bool settingCols;             // 程序设列宽的护栏，屏蔽 AddValueChanged 回写

        // ---------- 第十二轮新增 ----------
        private readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();   // 每个入库文件夹一个
        private bool watchEnabled = true;     // cfg watch=1
        private bool dirty;                   // 事件线程只置这个
        private DateTime dirtyAt;             // 最后一次变动的时刻
        private bool rescanning;              // 一次只跑一个重扫，别堆积
        private bool rescanNotify;            // 这次 Merge 是监视触发的重扫，报「发现新文件」

        // 当前这首歌的歌词原文（面板里那份），复制 / 另存直接用它，不重解析
        private string lyricRaw;

        // 桌面歌词
        private Window deskWin;               // 那个无边框小窗
        private TextBlock deskText;           // 里面那行字
        private bool deskLyricOn;             // cfg desklyric
        private string deskShown = "";        // 上次写进去的文字，一样就不重设
        private double deskFont = 26;         // cfg deskfont（14–64）
        private bool deskPosSet;              // cfg 里有没有 deskpos
        private double deskPosL;              // cfg deskpos 的 left
        private double deskPosT;              // cfg deskpos 的 top
        private DispatcherTimer deskSaveTimer;    // 300ms 收口：滚轮连滚别每下都写盘
        private DispatcherTimer searchTimer;      // 200ms 防抖：搜索框停手才重建列表
        private bool deskPlacing;             // 程序自己摆窗时别把位置记成「用户拖的」

        // 开机自启（状态存在注册表，不进 cfg）
        private bool autoRunOn;
        private bool syncingTray;             // 程序回写勾选状态时挡住 CheckedChanged，别自激

        // 第十八轮：全局快捷键。hotkeys=1 才注册；注册不上的记名字，报给用户看
        private bool hotkeysOn = true;
        private readonly List<int> hotkeyIds = new List<int>();          // 真注册成功的 ID，注销时照着退
        private readonly List<string> hotkeyFailed = new List<string>(); // 没抢到的组合名

        private static readonly double[] Speeds = { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0 };
        private static readonly int[] SleepMins = { 15, 30, 60, 90 };

        private static readonly string[] ModeNames = { "顺序播放", "列表循环", "单曲循环", "随机播放" };
        private const double LyricLineHeight = 42;   // 一行两层：原文 13 + 简体 11

        // 单实例：窗口标题必须是这个（FindWindow 靠它找人），改标题这条链就断
        private const string WindowTitle = "WhalePlayer";
        private const string MutexName = "Local\\WhalePlayer.Single";   // Local\ 不用 Global\：多用户登录互不干扰
        private const int WM_COPYDATA = 0x004A;

        // 第十八轮：全局快捷键 / 媒体键
        private const int WM_HOTKEY = 0x0312;
        private const int WM_APPCOMMAND = 0x0319;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint VK_SPACE = 0x20;
        private const uint VK_LEFT = 0x25;
        private const uint VK_RIGHT = 0x27;
        private const uint VK_MEDIA_NEXT_TRACK = 0xB0;
        private const uint VK_MEDIA_PREV_TRACK = 0xB1;
        private const uint VK_MEDIA_PLAY_PAUSE = 0xB3;
        private const int APPCOMMAND_MEDIA_NEXTTRACK = 11;
        private const int APPCOMMAND_MEDIA_PREVIOUSTRACK = 12;
        private const int APPCOMMAND_MEDIA_PLAY_PAUSE = 14;
        private const int HotKeyBase = 0x5101;          // 0x5101..0x5106，六条挨着排
        private const int HotKeyCount = 6;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [StructLayout(LayoutKind.Sequential)]
        public struct COPYDATASTRUCT
        {
            public IntPtr dwData;
            public int cbData;
            public IntPtr lpData;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref COPYDATASTRUCT lParam);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        // 没有 manifest，只能自己声明 DPI 感知，不然整个窗口先按 96 DPI 画一次再被系统拉伸，字发虚
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        public static void Main()
        {
            try { SetProcessDPIAware(); }
            catch { }                        // 老系统上没有这个 API 就算了，退回系统拉伸

            bool created = false;
            Mutex mutex = null;
            try { mutex = new Mutex(true, MutexName, out created); }
            catch { created = true; }        // 锁都建不出来，就当没有单实例限制，别挡着启动

            if (!created && HandOffToRunning())
            {
                // 参数已经递给第一个实例了，这边直接退，不起第二个窗口
                try { mutex.Dispose(); }
                catch { }
                return;
            }

            Application app = new Application();
            app.Run(new MainWindow());

            if (mutex != null && created)
            {
                try { mutex.ReleaseMutex(); }
                catch { }
            }
            try
            {
                if (mutex != null) mutex.Dispose();
            }
            catch { }
        }

        // 把命令行参数交给已经在跑的那个实例；成功递出去返回 true
        private static bool HandOffToRunning()
        {
            IntPtr hwnd = IntPtr.Zero;
            for (int i = 0; i < 20; i++)
            {
                hwnd = FindWindow(null, WindowTitle);
                if (hwnd != IntPtr.Zero) break;
                Thread.Sleep(100);                  // 第二实例启动太快时窗口还没建好，最多等 2 秒
            }
            if (hwnd == IntPtr.Zero) return false;  // 实在找不到：自己起一个正常窗口，别死循环

            string[] args = CliArgs();
            SendPaths(hwnd, args);                  // 参数为空也要发：这一下同时是「把窗口叫回来」的信号
            ShowWindow(hwnd, 9);                    // 9 = SW_RESTORE
            SetForegroundWindow(hwnd);
            return true;
        }

        // 命令行参数去掉 [0]（exe 自己），顺带清掉可能残留的引号
        private static string[] CliArgs()
        {
            string[] raw = Environment.GetCommandLineArgs();
            if (raw == null || raw.Length <= 1) return new string[0];
            List<string> res = new List<string>();
            for (int i = 1; i < raw.Length; i++)
            {
                string a = raw[i];
                if (string.IsNullOrEmpty(a)) continue;
                a = a.Trim();
                if (a.Length >= 2 && a[0] == '"' && a[a.Length - 1] == '"') a = a.Substring(1, a.Length - 2);
                if (a.Length == 0) continue;
                res.Add(a);
            }
            return res.ToArray();
        }

        // WM_COPYDATA 发参数：UTF-8 字节整块拷过去，中文路径才不会成乱码
        private static void SendPaths(IntPtr hwnd, string[] paths)
        {
            IntPtr buf = IntPtr.Zero;
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(string.Join("\n", paths));
                buf = Marshal.AllocHGlobal(bytes.Length + 1);
                Marshal.Copy(bytes, 0, buf, bytes.Length);
                Marshal.WriteByte(buf, bytes.Length, 0);

                COPYDATASTRUCT cds = new COPYDATASTRUCT();
                cds.dwData = IntPtr.Zero;
                cds.cbData = bytes.Length;
                cds.lpData = buf;
                // SendMessage 是同步的：对方处理完才返回，所以这里 Freed 掉缓冲区是安全的
                SendMessage(hwnd, WM_COPYDATA, IntPtr.Zero, ref cds);
            }
            catch
            {
            }
            finally
            {
                if (buf != IntPtr.Zero)
                {
                    try { Marshal.FreeHGlobal(buf); }
                    catch { }
                }
            }
        }

        // 注册六条：前三条是 Ctrl+Alt 组合，后三条是媒体键（多半抢不过系统，所以还有 WM_APPCOMMAND 兜底）
        private void RegisterHotKeys()
        {
            UnregisterHotKeys();
            hotkeyFailed.Clear();
            if (!hotkeysOn) return;
            IntPtr h = IntPtr.Zero;
            try { h = new WindowInteropHelper(this).Handle; }
            catch { h = IntPtr.Zero; }
            if (h == IntPtr.Zero)
            {
                hotkeyFailed.Add("窗口句柄未就绪");
                return;
            }
            TryHotKey(h, 0, "Ctrl+Alt+空格", MOD_CONTROL | MOD_ALT, VK_SPACE);
            TryHotKey(h, 1, "Ctrl+Alt+→", MOD_CONTROL | MOD_ALT, VK_RIGHT);
            TryHotKey(h, 2, "Ctrl+Alt+←", MOD_CONTROL | MOD_ALT, VK_LEFT);
            TryHotKey(h, 3, "媒体键 播放/暂停", 0, VK_MEDIA_PLAY_PAUSE);
            TryHotKey(h, 4, "媒体键 下一首", 0, VK_MEDIA_NEXT_TRACK);
            TryHotKey(h, 5, "媒体键 上一首", 0, VK_MEDIA_PREV_TRACK);
        }

        private void TryHotKey(IntPtr h, int slot, string name, uint mod, uint vk)
        {
            int id = HotKeyBase + slot;
            bool ok;
            try { ok = RegisterHotKey(h, id, mod, vk); }
            catch { ok = false; }
            if (ok) hotkeyIds.Add(id);
            else hotkeyFailed.Add(name);              // 抢不到就记一笔，别崩也别弹窗
        }

        private void UnregisterHotKeys()
        {
            IntPtr h = IntPtr.Zero;
            try { h = new WindowInteropHelper(this).Handle; }
            catch { h = IntPtr.Zero; }
            for (int i = 0; i < hotkeyIds.Count; i++)
            {
                try { UnregisterHotKey(h, hotkeyIds[i]); }
                catch { }
            }
            hotkeyIds.Clear();
        }

        private void OnHotKey(int id)
        {
            switch (id - HotKeyBase)
            {
                case 0: TogglePlay(); break;           // Ctrl+Alt+空格
                case 1: Next(false); break;            // Ctrl+Alt+→
                case 2: Prev(); break;                 // Ctrl+Alt+←
                case 3: TogglePlay(); break;           // 媒体键 播放/暂停
                case 4: Next(false); break;            // 媒体键 下一首
                case 5: Prev(); break;                 // 媒体键 上一首
            }
        }

        private string HotKeySummary()
        {
            int ok = HotKeyCount - hotkeyFailed.Count;
            if (ok < 0) ok = 0;
            return "快捷键已开启（" + ok.ToString(CultureInfo.InvariantCulture) + "/"
                + HotKeyCount.ToString(CultureInfo.InvariantCulture) + " 成功）";
        }

        private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // 全局快捷键：自己抢到的那几条
            if (msg == WM_HOTKEY)
            {
                try { OnHotKey(wParam.ToInt32()); }
                catch { }
                handled = true;
                return IntPtr.Zero;
            }
            // 媒体键：抢不到 RegisterHotKey 时，系统会把 APPCOMMAND 递过来，这里兜底
            if (msg == WM_APPCOMMAND)
            {
                int cmd = (int)((lParam.ToInt64() >> 16) & 0xFFF);
                if (cmd == APPCOMMAND_MEDIA_PLAY_PAUSE)
                {
                    try { TogglePlay(); } catch { }
                    handled = true;
                    return new IntPtr(1);
                }
                if (cmd == APPCOMMAND_MEDIA_NEXTTRACK)
                {
                    try { Next(false); } catch { }
                    handled = true;
                    return new IntPtr(1);
                }
                if (cmd == APPCOMMAND_MEDIA_PREVIOUSTRACK)
                {
                    try { Prev(); } catch { }
                    handled = true;
                    return new IntPtr(1);
                }
            }
            if (msg != WM_COPYDATA) return IntPtr.Zero;
            try
            {
                COPYDATASTRUCT cds = (COPYDATASTRUCT)Marshal.PtrToStructure(lParam, typeof(COPYDATASTRUCT));
                if (cds.lpData != IntPtr.Zero && cds.cbData > 0)
                {
                    byte[] buf = new byte[cds.cbData];
                    Marshal.Copy(cds.lpData, buf, 0, cds.cbData);   // 按字节拷，别用 PtrToStringAnsi
                    string text = Encoding.UTF8.GetString(buf);
                    string[] parts = text.Split('\n');
                    List<string> list = new List<string>();
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string s = parts[i];
                        if (string.IsNullOrEmpty(s)) continue;
                        s = s.Trim();
                        if (s.Length > 0) list.Add(s);
                    }
                    OpenPaths(list);
                }
            }
            catch
            {
            }
            // 别人又启动了一次 exe，说明想用这个程序：把自己叫回前台
            // （外面那个 ShowWindow(SW_RESTORE) 叫不醒 Hide() 过的 WPF 窗口，得由自己来 Show）
            try { ShowMainWindow(); }
            catch { }
            handled = true;
            return new IntPtr(1);                   // 应答一下，表示收到了
        }

        // 命令行 / 第二个实例递过来的路径：目录进库，文件交给 AddFiles
        private void OpenPaths(IList<string> paths)
        {
            if (paths == null || paths.Count == 0) return;
            List<string> files = new List<string>();
            for (int i = 0; i < paths.Count; i++)
            {
                string p = paths[i];
                if (string.IsNullOrEmpty(p)) continue;
                try
                {
                    if (Directory.Exists(p)) AddFolder(p);
                    else if (File.Exists(p))
                    {
                        // 第一个音频文件留着自动播；这里不能立刻 PlayTrack，异步扫描还没入库
                        if (pendingPlay == null && Tagger.IsAudio(p)) pendingPlay = p;
                        files.Add(p);
                    }
                }
                catch
                {
                }
            }
            if (files.Count > 0) AddFiles(files);
        }

        // 命令行参数拆成「目录」和「音频文件」两堆
        private static void SplitArgs(string[] args, List<string> dirs, List<string> files)
        {
            if (args == null) return;
            for (int i = 0; i < args.Length; i++)
            {
                string p = args[i];
                if (string.IsNullOrEmpty(p)) continue;
                string full;
                try { full = Path.GetFullPath(p); }
                catch { continue; }
                if (Directory.Exists(full)) dirs.Add(full);
                else if (File.Exists(full) && Tagger.IsAudio(full)) files.Add(full);
            }
        }

        public MainWindow()
        {
            BuildUi();
            HookPlayer();
            LoadConfig();
            // 先把缓存目录立起来，不然看着像没生效（内容等搜到歌词 / 封面才写）
            MediaCacheDir("lyric");
            MediaCacheDir("cover");
            BuildTray();
            UpdateModeButton();
            RebuildWatchers();          // 按 cfg 里的文件夹挂上监视（watch=1 才挂）

            // 命令行：目录直接进库，文件塞进这一轮扫描，第一首等入库后再自动播
            List<string> cliDirs = new List<string>();
            List<string> cliFiles = new List<string>();
            SplitArgs(CliArgs(), cliDirs, cliFiles);
            for (int i = 0; i < cliDirs.Count; i++) folders.Add(cliDirs[i]);
            if (cliDirs.Count > 0) RebuildWatchers();     // 命令行带进来的文件夹也得盯着
            if (cliFiles.Count > 0) pendingPlay = cliFiles[0];

            UpdateLibText();
            List<string> roots = new List<string>(folders);
            List<string> loose = CollectLoose(savedOrder);
            for (int i = 0; i < cliFiles.Count; i++) loose.Add(cliFiles[i]);
            if (roots.Count > 0 || loose.Count > 0)
            {
                ScanFolders(roots, loose);
            }
            else
            {
                ShowInfo("还没有歌曲，点「打开文件夹」或把文件夹 / 音频拖进来");
            }

            Closing += delegate(object s, CancelEventArgs e)
            {
                CaptureDeskPos();                   // 拖完 300ms 内就关窗也不会丢位置
                EndSession();                       // 关窗 / 收进托盘都先把这一遍的时长结算掉
                SaveConfig();                       // 先存再藏
                if (trayEnabled && !quitting && tray != null)
                {
                    // 点 X 只收起来：窗口 Hide、进程和正在放的音乐都留着
                    // 真要退出走托盘「退出」，Application.ShutdownMode 是 OnLastWindowClose，
                    // Hide 不算关闭，所以这里不会误退
                    e.Cancel = true;
                    Hide();
                }
            };
            Closed += delegate
            {
                try { timer.Stop(); }
                catch { }
                try { if (searchTimer != null) searchTimer.Stop(); }
                catch { }
                try { player.Close(); }
                catch { }
                DisposeWatchers();                  // 监视器不收会拖住进程
                UnregisterHotKeys();                // 全局快捷键一条都不留
                HideDeskLyric();                    // 不关会留一个影子窗口
                DisposeTray();                      // 不留幽灵图标
            };

            // 第二个实例用 WM_COPYDATA 递参数，得先挂上窗口消息钩子
            SourceInitialized += delegate
            {
                try
                {
                    HwndSource src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
                    if (src != null) src.AddHook(WndProcHook);
                    RegisterHotKeys();              // 句柄有了才抢得到全局快捷键
                }
                catch
                {
                }
            };
        }

        // ============================ 界面 ============================
        private void BuildUi()
        {
            Title = WindowTitle;
            Width = 1060;
            Height = 680;
            MinWidth = 1000;                     // 左栏 236 + 右区至少 584 + 歌词 240
            MinHeight = 460;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = P.Bg;
            Foreground = P.Text;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            FontSize = 13;
            UseLayoutRounding = true;
            AllowDrop = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            // ---------- 外层：左栏 + 右区 ----------
            // root 的行结构不动，只在外面加一列；左栏宽度靠 sideBar.Width 撑开（Auto 列）
            shell = new Grid();
            shell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                       // 左栏
            shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // 右区
            Content = shell;

            root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });     // 0 顶栏
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });  // 1 列表 / 墙 / 歌词
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });     // 2 播放条

            // 左栏放到最后建（里面要用 libText，那时才存在）
            Grid.SetColumn(root, 1);
            shell.Children.Add(root);

            // ---------- 顶栏 ----------
            top = new Border();
            top.Background = P.Bar;
            top.BorderBrush = P.Border;
            top.BorderThickness = new Thickness(0, 0, 0, 1);
            top.Padding = new Thickness(12, 7, 12, 7);
            Grid.SetRow(top, 0);
            root.Children.Add(top);

            Grid tg = new Grid();
            // 1* / Auto / 1*：搜索框占中间那列，左右留等宽空白，视觉上居中
            tg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.Child = tg;

            // 左边只剩两个批量按钮：打开播放列表 / 查找重复 / 快捷键 / 设置都挪到左栏去了
            StackPanel topLeft = new StackPanel();
            topLeft.Orientation = Orientation.Horizontal;
            topLeft.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(topLeft, 0);
            tg.Children.Add(topLeft);

            // 批量搜封面：只有专辑 / 歌手视图才给看，跑起来后自己变「停止搜索」
            coverBatchBtn = MakeButton("搜索全部封面", 108, 26);
            coverBatchBtn.Margin = new Thickness(0, 0, 0, 0);
            coverBatchBtn.ToolTip = "整张专辑排队搜封面（专辑视图）";
            coverBatchBtn.Visibility = Visibility.Collapsed;
            coverBatchBtn.Click += delegate { OnCoverBatchClick(); };
            topLeft.Children.Add(coverBatchBtn);

            // 批量搜歌词：同上，跟封面批量互不影响
            lyricBatchBtn = MakeButton("搜索所有歌词", 108, 26);
            lyricBatchBtn.Margin = new Thickness(6, 0, 0, 0);
            lyricBatchBtn.ToolTip = "给还没有歌词的歌排队搜一遍（专辑视图）";
            lyricBatchBtn.Visibility = Visibility.Collapsed;
            lyricBatchBtn.Click += delegate { OnLyricBatchClick(); };
            topLeft.Children.Add(lyricBatchBtn);

            // 统计文字挂在左栏品牌下面（BuildSideBar 里建），这里只留字段
            libText = new TextBlock();
            libText.Foreground = P.Sub;
            libText.FontSize = 10;
            libText.VerticalAlignment = VerticalAlignment.Center;
            libText.TextTrimming = TextTrimming.CharacterEllipsis;
            libText.Text = "";

            Grid sg = new Grid();
            sg.Width = 260;
            sg.Height = 30;
            Grid.SetColumn(sg, 1);
            tg.Children.Add(sg);

            search = new TextBox();
            search.Background = P.Ctrl;
            search.Foreground = P.Text;
            search.BorderBrush = P.Border;
            search.BorderThickness = new Thickness(1);
            search.Padding = new Thickness(8, 4, 8, 4);
            search.VerticalContentAlignment = VerticalAlignment.Center;
            search.CaretBrush = P.Text;
            search.SelectionBrush = P.Sel;
            search.ToolTip = "搜索标题 / 歌手 / 专辑";

            // 搜索防抖：停手 200ms 才重建一次，库大了别每敲一个字全表扫
            searchTimer = new DispatcherTimer();
            searchTimer.Interval = TimeSpan.FromMilliseconds(200);
            searchTimer.Tick += delegate
            {
                searchTimer.Stop();
                RebuildView();
            };

            search.TextChanged += delegate
            {
                if (watermark != null)
                    watermark.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                // 第二十轮：在热力图里打字 = 想找歌，直接切回歌曲视图，别让隐藏的列表在后台被重建
                if (viewKind == VkHeat)
                {
                    if (search.Text.Length > 0) { ShowAllSongs(); return; }
                    return;
                }
                if (searchTimer == null) { RebuildView(); return; }
                searchTimer.Stop();                          // 重新计时，不排队
                if (search.Text.Length == 0) RebuildView();  // 清空立刻刷
                else searchTimer.Start();
            };
            sg.Children.Add(search);

            watermark = new TextBlock();
            watermark.Text = "搜索标题 / 歌手 / 专辑";
            watermark.Foreground = P.Sub;
            watermark.Margin = new Thickness(10, 0, 0, 0);
            watermark.VerticalAlignment = VerticalAlignment.Center;
            watermark.IsHitTestVisible = false;
            sg.Children.Add(watermark);

            // ---------- 列表 ----------
            host = new Grid();
            Grid.SetRow(host, 1);
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 320 });
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            // 第 0 行放「我的听歌历史」那条小字 + 清空按钮，平时收起来高度为 0；第 1 行还是列表 / 墙
            host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.Children.Add(host);

            list = new ListView();
            list.Background = P.Bg;
            list.Foreground = P.Text;
            list.BorderThickness = new Thickness(0);
            list.SelectionMode = SelectionMode.Extended;      // Ctrl / Shift 多选
            list.ItemContainerStyle = BuildItemStyle();
            list.AllowDrop = true;
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
            list.MouseDoubleClick += OnListDoubleClick;
            list.ContextMenu = BuildListMenu();
            list.ContextMenuOpening += delegate { FillListMenu(list.ContextMenu); };   // 每次弹出前按当前 folders / 开关重填
            list.PreviewMouseRightButtonDown += OnListPreviewRightDown;
            list.PreviewMouseLeftButtonDown += OnListPreviewDown;
            list.PreviewMouseLeftButtonUp += OnListPreviewUp;
            list.MouseMove += OnListMouseMove;
            list.DragOver += OnListDragOver;
            list.Drop += OnListDrop;
            // Ctrl+A 全选：ListView 自己不认这个键，搜索框里按还得是「全选文字」，所以分开走
            list.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.A && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    list.SelectAll();
                    e.Handled = true;
                }
            };
            Grid.SetColumn(list, 0);
            Grid.SetRow(list, 1);
            host.Children.Add(list);

            // ---------- 历史条：只在「我的听歌历史」视图里露出来 ----------
            histBar = new Grid();
            histBar.Background = P.Bar;
            histBar.Height = 30;
            histBar.Visibility = Visibility.Collapsed;
            histBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            histBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(histBar, 0);
            Grid.SetRow(histBar, 0);
            host.Children.Add(histBar);

            histHint = new TextBlock();
            histHint.Foreground = P.Sub;
            histHint.FontSize = 11;
            histHint.VerticalAlignment = VerticalAlignment.Center;
            histHint.Margin = new Thickness(14, 0, 0, 0);
            histHint.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(histHint, 0);
            histBar.Children.Add(histHint);

            Button histClear = MakeButton("清空历史", 78, 22);
            histClear.FontSize = 11;
            histClear.Margin = new Thickness(0, 0, 12, 0);
            histClear.VerticalAlignment = VerticalAlignment.Center;
            histClear.HorizontalAlignment = HorizontalAlignment.Right;
            histClear.Click += delegate { ClearHistory(); };
            Grid.SetColumn(histClear, 1);
            histBar.Children.Add(histClear);

            gv = new GridView();
            gv.ColumnHeaderContainerStyle = BuildHeaderStyle();
            list.View = gv;
            BuildColumns(false, false);    // 五列：标题 / 歌手 / 专辑 / 时长 / ♥
            // 表头点击排序。列头模板是自己画的 Border+ContentPresenter，冒泡上来的 Click 得在 list 这层接
            list.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(OnHeaderClick), true);
            list.ItemsSource = view;
            list.SizeChanged += delegate { FitColumns(); };

            emptyHint = new StackPanel();
            emptyHint.Orientation = Orientation.Vertical;
            emptyHint.HorizontalAlignment = HorizontalAlignment.Center;
            emptyHint.VerticalAlignment = VerticalAlignment.Center;
            emptyHint.IsHitTestVisible = false;
            Grid.SetColumn(emptyHint, 0);
            Grid.SetRow(emptyHint, 1);
            host.Children.Add(emptyHint);

            TextBlock emptyGlyph = new TextBlock();
            emptyGlyph.Text = "♪";
            emptyGlyph.FontSize = 40;
            emptyGlyph.Foreground = P.Dim;
            emptyGlyph.HorizontalAlignment = HorizontalAlignment.Center;
            emptyHint.Children.Add(emptyGlyph);

            emptyMsg = new TextBlock();
            emptyMsg.FontSize = 11;
            emptyMsg.Foreground = P.Sub;
            emptyMsg.HorizontalAlignment = HorizontalAlignment.Center;
            emptyMsg.Margin = new Thickness(0, 10, 0, 0);
            emptyMsg.Text = "把音乐文件夹拖进来";
            emptyHint.Children.Add(emptyMsg);

            emptySub = new TextBlock();
            emptySub.FontSize = 11;
            emptySub.Foreground = P.Sub;
            emptySub.HorizontalAlignment = HorizontalAlignment.Center;
            emptySub.Margin = new Thickness(0, 4, 0, 0);
            emptySub.Text = "或者点左栏的 ＋ 添加文件夹";
            emptyHint.Children.Add(emptySub);

            // ---------- 专辑封面墙（和 list 抢同一格，默认藏着） ----------
            albumPanel = new ScrollViewer();
            albumPanel.Background = P.Bg;
            albumPanel.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            albumPanel.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            albumPanel.Visibility = Visibility.Collapsed;
            Grid.SetColumn(albumPanel, 0);
            Grid.SetRow(albumPanel, 1);
            host.Children.Add(albumPanel);

            albumWall = new WrapPanel();
            albumWall.ItemWidth = 132;                 // 块宽 132 + 块间距 14
            albumWall.Margin = new Thickness(14, 14, 14, 14);
            albumWall.Background = Brushes.Transparent; // 不设的话空白处收不到鼠标，右键菜单弹不出来
            albumWall.ContextMenu = BuildWallMenu();
            albumPanel.Content = albumWall;

            // ---------- 第二十轮：听歌热力图（和列表抢同一格，默认藏着） ----------
            heatPanel = new Grid();
            heatPanel.Background = P.Bg;
            heatPanel.Visibility = Visibility.Collapsed;
            Grid.SetColumn(heatPanel, 0);
            Grid.SetRow(heatPanel, 0);
            Grid.SetRowSpan(heatPanel, 2);
            heatPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            heatPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            host.Children.Add(heatPanel);

            Grid heatBarG = new Grid();
            heatBarG.Background = P.Bar;
            heatBarG.Height = 30;
            Grid.SetRow(heatBarG, 0);
            heatPanel.Children.Add(heatBarG);

            heatHint = new TextBlock();
            heatHint.Foreground = P.Sub;
            heatHint.FontSize = 11;
            heatHint.VerticalAlignment = VerticalAlignment.Center;
            heatHint.Margin = new Thickness(14, 0, 12, 0);
            heatHint.TextTrimming = TextTrimming.CharacterEllipsis;
            heatHint.Text = "";
            heatBarG.Children.Add(heatHint);

            heatHost = new Grid();
            Grid.SetRow(heatHost, 1);
            heatPanel.Children.Add(heatHost);
            heatHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16) });                       // 月份
            heatHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });    // 画布
            heatHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });                      // 图例

            heatMonth = new Canvas();
            heatMonth.ClipToBounds = true;
            Grid.SetRow(heatMonth, 0);
            heatHost.Children.Add(heatMonth);

            heatCanvas = new Canvas();
            heatCanvas.ClipToBounds = true;
            heatCanvas.Background = Brushes.Transparent;
            Grid.SetRow(heatCanvas, 1);
            heatHost.Children.Add(heatCanvas);

            heatLegend = new StackPanel();
            heatLegend.Orientation = Orientation.Horizontal;
            heatLegend.VerticalAlignment = VerticalAlignment.Top;
            heatLegend.Margin = new Thickness(0, 6, 0, 0);
            heatLegend.IsHitTestVisible = false;
            Grid.SetRow(heatLegend, 2);
            heatHost.Children.Add(heatLegend);

            heatEmpty = new TextBlock();
            heatEmpty.Text = "还没有播放记录";
            heatEmpty.FontSize = 11;
            heatEmpty.Foreground = P.Sub;
            heatEmpty.HorizontalAlignment = HorizontalAlignment.Center;
            heatEmpty.VerticalAlignment = VerticalAlignment.Center;
            heatEmpty.Visibility = Visibility.Collapsed;
            heatEmpty.IsHitTestVisible = false;
            Grid.SetRow(heatEmpty, 1);
            heatPanel.Children.Add(heatEmpty);

            // 拉窗口时重算格子：60ms 合并一次，别每个像素重画
            heatTimer = new DispatcherTimer();
            heatTimer.Interval = TimeSpan.FromMilliseconds(60);
            heatTimer.Tick += delegate { heatTimer.Stop(); RedrawHeat(); };
            SizeChangedEventHandler heatResize = delegate { if (heatTimer != null) { heatTimer.Stop(); heatTimer.Start(); } };
            heatCanvas.SizeChanged += heatResize;
            heatHost.SizeChanged += heatResize;

            // ---------- 歌词面板 ----------
            lyricPanel = new Border();
            lyricPanel.Width = lyricWidth;
            lyricPanel.MinWidth = 180;
            lyricPanel.MaxWidth = 520;
            lyricPanel.Background = P.Bg;
            lyricPanel.BorderBrush = P.Border;
            lyricPanel.BorderThickness = new Thickness(1, 0, 0, 0);
            Grid.SetColumn(lyricPanel, 2);
            Grid.SetRowSpan(lyricPanel, 2);
            host.Children.Add(lyricPanel);

            // 分隔条：拖它改歌词面板宽度
            GridSplitter split = new GridSplitter();
            split.Width = 5;
            split.HorizontalAlignment = HorizontalAlignment.Center;
            split.VerticalAlignment = VerticalAlignment.Stretch;
            split.Background = P.Border;
            split.ResizeDirection = GridResizeDirection.Columns;
            split.ResizeBehavior = GridResizeBehavior.PreviousAndNext;
            split.Cursor = Cursors.SizeWE;
            Grid.SetColumn(split, 1);
            Grid.SetRowSpan(split, 2);
            split.DragCompleted += delegate
            {
                if (lyricPanel != null)
                {
                    double w = lyricPanel.ActualWidth;
                    if (w < 180) w = 180;
                    if (w > 520) w = 520;
                    lyricWidth = w;
                    lyricPanel.Width = w;
                }
            };
            host.Children.Add(split);

            Grid lyricGrid = new Grid();
            lyricGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            lyricGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            lyricPanel.Child = lyricGrid;

            TextBlock lyricHead = new TextBlock();
            lyricHead.Text = "歌词";
            lyricHead.Foreground = P.Sub;
            lyricHead.FontSize = 12;
            lyricHead.Margin = new Thickness(14, 10, 14, 6);
            Grid.SetRow(lyricHead, 0);
            lyricGrid.Children.Add(lyricHead);

            lyricsScroll = new ScrollViewer();
            lyricsScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            lyricsScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            lyricsScroll.CanContentScroll = false;
            Grid.SetRow(lyricsScroll, 1);
            lyricGrid.Children.Add(lyricsScroll);

            lyricsStack = new StackPanel();
            lyricsStack.Margin = new Thickness(14, 4, 14, 12);
            lyricsScroll.Content = lyricsStack;

            ShowNoLyric();

            // ---------- 播放条 ----------
            bottom = new Border();
            bottom.Background = P.Bar;
            bottom.BorderBrush = P.Border;
            bottom.BorderThickness = new Thickness(0, 1, 0, 0);
            bottom.Padding = new Thickness(14, 8, 14, 10);
            Grid.SetRow(bottom, 2);
            root.Children.Add(bottom);

            Grid bg = new Grid();
            bg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });      // 0 状态文字（独占一行）
            bg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });        // 1 进度
            bg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });        // 2 走带 / 音量
            bottom.Child = bg;

            // 状态行：左边状态文字（*，够放四五十个字），右边留一块 Auto 给统计
            Grid srow = new Grid();
            srow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            srow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bg.Children.Add(srow);

            Grid prow = new Grid();
            prow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            prow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            prow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // 状态文字
            prow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // 总时长
            Grid.SetRow(prow, 1);
            bg.Children.Add(prow);

            curTime = MakeTimeText("00:00");
            curTime.HorizontalAlignment = HorizontalAlignment.Left;
            prow.Children.Add(curTime);

            progSlider = new Slider();
            progSlider.Minimum = 0;
            progSlider.Maximum = 1;
            progSlider.Value = 0;
            progSlider.Height = 22;
            progSlider.VerticalAlignment = VerticalAlignment.Center;
            progSlider.Margin = new Thickness(8, 0, 8, 0);
            progSlider.IsMoveToPointEnabled = true;
            progSlider.Background = P.Ctrl;
            progSlider.BorderBrush = P.Border;
            progSlider.PreviewMouseLeftButtonDown += delegate { dragSeek = true; };
            progSlider.PreviewMouseLeftButtonUp += delegate { EndDragSeek(); };
            progSlider.LostMouseCapture += delegate { if (dragSeek) EndDragSeek(); };
            progSlider.ValueChanged += delegate
            {
                if (dragSeek)
                    curTime.Text = Track.Fmt(TimeSpan.FromSeconds(progSlider.Value));
            };
            Grid.SetColumn(progSlider, 1);
            prow.Children.Add(progSlider);

            totalTime = MakeTimeText("00:00");
            totalTime.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(totalTime, 3);
            prow.Children.Add(totalTime);

            // 左列给个 MinWidth，让播放键大致落在窗口中间；不给到跟右列一样宽是怕窗口收到 860 时把中列挤扁
            Grid crow = new Grid();
            crow.Margin = new Thickness(0, 8, 0, 0);
            // 左列给个 MinWidth 让播放键大致居中；加了左栏以后 300 太占，收到 250，
            // 不然窗口拉到 1000 时中列只剩几十像素，上一首 / 模式会被裁掉
            crow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 250 });
            crow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            crow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetRow(crow, 2);
            bg.Children.Add(crow);

            // ---- 左列：迷你按钮 + 封面 + 歌名 / 歌手 ----
            StackPanel left = new StackPanel();
            left.Orientation = Orientation.Horizontal;
            left.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(left, 0);
            crow.Children.Add(left);

            miniBtn = MakeGlyphButton("▾", 30);
            miniBtn.Margin = new Thickness(0, 0, 12, 0);
            miniBtn.ToolTip = "迷你模式";
            miniBtn.Click += delegate { ToggleMini(); };
            left.Children.Add(miniBtn);

            Border coverBox = new Border();
            coverBox.Width = 48;
            coverBox.Height = 48;
            coverBox.Background = P.Ctrl;
            coverBox.BorderBrush = P.Border;
            coverBox.BorderThickness = new Thickness(1);
            coverBox.CornerRadius = new CornerRadius(3);
            coverBox.Margin = new Thickness(0, 0, 12, 0);
            coverBox.VerticalAlignment = VerticalAlignment.Center;
            coverBox.ClipToBounds = true;
            coverBox.Cursor = Cursors.Hand;
            coverBox.ToolTip = "点击查看大图";
            coverBox.MouseLeftButtonUp += delegate { OpenCoverWindow(); };

            Grid coverGrid = new Grid();
            coverBox.Child = coverGrid;

            coverImg = new Image();
            coverImg.Stretch = Stretch.UniformToFill;
            coverImg.Visibility = Visibility.Collapsed;
            coverGrid.Children.Add(coverImg);

            coverPlaceholder = new TextBlock();
            coverPlaceholder.Text = "♪";
            coverPlaceholder.Foreground = P.Sub;
            coverPlaceholder.FontSize = 22;
            coverPlaceholder.HorizontalAlignment = HorizontalAlignment.Center;
            coverPlaceholder.VerticalAlignment = VerticalAlignment.Center;
            coverGrid.Children.Add(coverPlaceholder);

            left.Children.Add(coverBox);

            StackPanel names = new StackPanel();
            names.VerticalAlignment = VerticalAlignment.Center;
            left.Children.Add(names);

            npTitle = new TextBlock();
            npTitle.FontSize = 13;
            npTitle.Foreground = P.Text;
            npTitle.MaxWidth = 180;
            npTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            npTitle.Text = "未在播放";
            names.Children.Add(npTitle);

            npArtist = new TextBlock();
            npArtist.FontSize = 11;
            npArtist.Foreground = P.Sub;
            npArtist.MaxWidth = 180;
            npArtist.TextTrimming = TextTrimming.CharacterEllipsis;
            npArtist.Margin = new Thickness(0, 2, 0, 0);
            npArtist.Text = "";
            names.Children.Add(npArtist);

            // ---- 中列：上一首 / 播放 / 下一首 + 模式，整块居中 ----
            StackPanel mid = new StackPanel();
            mid.Orientation = Orientation.Horizontal;
            mid.HorizontalAlignment = HorizontalAlignment.Center;
            mid.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(mid, 1);
            crow.Children.Add(mid);

            Button prevBtn = MakeGlyphButton("⏮", 32);
            prevBtn.Height = 32;
            prevBtn.ToolTip = "上一首";
            prevBtn.Click += delegate { Prev(); };
            mid.Children.Add(prevBtn);

            playBtn = MakeGlyphButton("▶", 36);
            playBtn.Height = 36;
            playBtn.ToolTip = "播放 / 暂停（空格）";
            playBtn.Margin = new Thickness(6, 0, 6, 0);
            playBtn.Click += delegate { TogglePlay(); };
            mid.Children.Add(playBtn);

            Button nextBtn = MakeGlyphButton("⏭", 32);
            nextBtn.Height = 32;
            nextBtn.ToolTip = "下一首";
            nextBtn.Click += delegate { Next(false); };
            mid.Children.Add(nextBtn);

            // 播放模式：图标一个，完整说法挂 ToolTip
            modeBtn = MakeButton(ModeGlyph(mode), 34, 30);
            modeBtn.FontFamily = new FontFamily("Segoe UI Symbol");
            modeBtn.FontSize = 15;
            modeBtn.Margin = new Thickness(10, 0, 0, 0);
            modeBtn.ToolTip = "播放模式：" + ModeNames[mode] + "（点击切换）";
            modeBtn.Click += delegate
            {
                mode = (mode + 1) % 4;
                UpdateModeButton();
            };
            mid.Children.Add(modeBtn);

            // ---- 右列：倍速 / 定时 / 音量 ----
            StackPanel right = new StackPanel();
            right.Orientation = Orientation.Horizontal;
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 2);
            crow.Children.Add(right);

            speedBtn = MakeButton(SpeedText(speed), 52, 30);
            speedBtn.Margin = new Thickness(0, 0, 8, 0);
            speedBtn.ToolTip = "播放倍速";
            speedBtn.FontFamily = new FontFamily("Consolas");
            speedBtn.Click += delegate { ShowSpeedMenu(speedBtn); };
            right.Children.Add(speedBtn);

            sleepBtn = MakeButton("定时", 62, 30);
            sleepBtn.Margin = new Thickness(0, 0, 8, 0);
            sleepBtn.ToolTip = "睡眠定时";
            sleepBtn.Click += delegate { ShowSleepMenu(sleepBtn); };
            right.Children.Add(sleepBtn);

            TextBlock volCap = new TextBlock();
            volCap.Text = "音量";
            volCap.Foreground = P.Sub;
            volCap.VerticalAlignment = VerticalAlignment.Center;
            volCap.Margin = new Thickness(0, 0, 8, 0);
            right.Children.Add(volCap);

            volSlider = new Slider();
            volSlider.Minimum = 0;
            volSlider.Maximum = 100;
            volSlider.Value = 80;
            volSlider.Width = 120;
            volSlider.Height = 22;
            volSlider.VerticalAlignment = VerticalAlignment.Center;
            volSlider.IsMoveToPointEnabled = true;
            volSlider.Background = P.Ctrl;
            volSlider.BorderBrush = P.Border;
            right.Children.Add(volSlider);

            volText = new TextBlock();
            volText.Text = "80";
            volText.Foreground = P.Sub;
            volText.FontFamily = new FontFamily("Consolas");
            volText.VerticalAlignment = VerticalAlignment.Center;
            volText.Margin = new Thickness(8, 0, 0, 0);
            volText.Width = 28;
            volText.TextAlignment = TextAlignment.Right;
            right.Children.Add(volText);

            // 状态文字：独占播放条最上面一行，左边靠左，够长再说，尾巴省略、ToolTip 全文
            nowText = new TextBlock();
            nowText.Foreground = P.Sub;
            nowText.FontSize = 11;
            nowText.VerticalAlignment = VerticalAlignment.Center;
            nowText.HorizontalAlignment = HorizontalAlignment.Left;
            nowText.Margin = new Thickness(0, 0, 12, 0);
            nowText.TextTrimming = TextTrimming.CharacterEllipsis;
            nowText.TextAlignment = TextAlignment.Left;
            nowText.Text = "就绪";
            Grid.SetColumn(nowText, 0);
            srow.Children.Add(nowText);

            // 右端那块统计（曲数 / 过滤后首数），跟 UpdateLibText 一起刷
            statText = new TextBlock();
            statText.Foreground = P.SideSub;
            statText.FontSize = 11;
            statText.VerticalAlignment = VerticalAlignment.Center;
            statText.HorizontalAlignment = HorizontalAlignment.Right;
            statText.Text = "";
            Grid.SetColumn(statText, 1);
            srow.Children.Add(statText);

            volSlider.ValueChanged += delegate
            {
                double v = volSlider.Value / 100.0;
                if (v < 0) v = 0;
                if (v > 1) v = 1;
                // 归一化开着就带着当前这首的增益一起算，别一拖滑条就把增益冲掉
                double g = (normalizeOn && current != null && !openFromCache) ? GainFor(current.FilePath) : 0;
                player.Volume = Math.Max(0.0, Math.Min(1.0, v * Math.Pow(10, g / 20.0)));
                volText.Text = ((int)Math.Round(volSlider.Value)).ToString(CultureInfo.InvariantCulture);
            };

            PreviewKeyDown += OnKeyDown;
            DragOver += OnDragOver;
            Drop += OnDrop;

            player.Volume = 0.8;

            sideBar = BuildSideBar();
            Grid.SetColumn(sideBar, 0);
            shell.Children.Add(sideBar);

            SyncViewButtons();                            // 初始高亮「歌曲」

            // 迷你模式：双击播放条空白处切换（按钮 / 滑块自己吃掉了事件，冒泡到这的才是空白）
            bottom.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (e.ClickCount != 2) return;
                DependencyObject src = e.OriginalSource as DependencyObject;
                if (FindAncestor<ButtonBase>(src) != null) return;
                if (FindAncestor<TextBoxBase>(src) != null) return;
                if (FindAncestor<Slider>(src) != null) return;
                ToggleMini();
                e.Handled = true;
            };

            // 首帧布局后量一下播放条高度和标题栏高度，迷你模式要用；cfg 里 mini=1 也在这时恢复
            Loaded += delegate
            {
                try
                {
                    if (bottom != null) barH = bottom.ActualHeight;
                    if (root != null)
                    {
                        double ch = ActualHeight - root.ActualHeight;
                        if (ch > 0 && ch < 300) chromeH = ch;
                    }
                }
                catch
                {
                }
                if (mini) ApplyMiniVisual(true);
                if (deskLyricOn) ShowDeskLyric();     // cfg 里开着就建出来，别等下一次点菜单
            };
        }

        // ============================ 左栏 ============================
        private Border BuildSideBar()
        {
            Border bd = new Border();
            bd.Width = 236;
            bd.Background = P.Side;
            bd.BorderBrush = P.Border;
            bd.BorderThickness = new Thickness(0, 0, 1, 0);

            Grid g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                        // 0 品牌（固定）
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });  // 1 中段（可滚）
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                        // 2 底部（固定）
            bd.Child = g;

            // ---- 顶部：鲸鱼 + 名字 + 统计 ----
            StackPanel head = new StackPanel();
            head.Margin = new Thickness(18, 16, 18, 14);
            Grid.SetRow(head, 0);
            g.Children.Add(head);

            StackPanel brand = new StackPanel();
            brand.Orientation = Orientation.Horizontal;
            head.Children.Add(brand);

            StackPanel brandText = new StackPanel();
            brandText.VerticalAlignment = VerticalAlignment.Center;
            brandText.Margin = new Thickness(0, 0, 0, 0);
            brand.Children.Add(brandText);

            TextBlock appName = new TextBlock();
            appName.Text = "WhalePlayer";
            appName.FontSize = 15;
            appName.Foreground = P.Text;
            brandText.Children.Add(appName);

            TextBlock ver = new TextBlock();
            ver.Text = "v1.0 · 本地播放器";
            ver.FontSize = 10;
            ver.Foreground = P.SideSub;
            ver.Margin = new Thickness(0, 2, 0, 0);
            brandText.Children.Add(ver);

            // 原来的 libText（路径）现在在这儿显示统计，见 UpdateLibText
            sideStat = libText;
            if (sideStat != null)
            {
                sideStat.FontSize = 10;
                sideStat.Foreground = P.SideSub;
                sideStat.Margin = new Thickness(0, 10, 0, 0);
                sideStat.TextTrimming = TextTrimming.CharacterEllipsis;
                head.Children.Add(sideStat);
            }

            // ---- 中段：视图 + 文件夹（目录多了靠这一层滚） ----
            ScrollViewer sv = new ScrollViewer();
            // 滚动条不画：默认模板是系统浅色的，在 #131313 上像一道白条；目录多了照样能滚（滚轮）
            sv.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            sv.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            sv.CanContentScroll = false;
            Grid.SetRow(sv, 1);
            g.Children.Add(sv);

            StackPanel midStack = new StackPanel();
            sv.Content = midStack;

            midStack.Children.Add(SideCaption("音乐库", new Thickness(20, 8, 22, 8)));

            sideNavStack = new StackPanel();
            midStack.Children.Add(sideNavStack);

            AddSideRow(sideNavStack, "歌曲", VkSongs, null);
            AddSideRow(sideNavStack, "专辑", VkAlbum, null);
            AddSideRow(sideNavStack, "歌手", VkArtist, null);
            AddSideRow(sideNavStack, "我喜欢", VkFav, null);
            AddSideRow(sideNavStack, "最近", VkRecent, null);
            AddSideRow(sideNavStack, "我的听歌历史", VkHistory, null);
            AddSideRow(sideNavStack, "听歌热力图", VkHeat, null);

            midStack.Children.Add(SideCaption("文件夹", new Thickness(20, 14, 22, 8)));

            folderStack = new StackPanel();
            midStack.Children.Add(folderStack);

            Border addDir = MakeSideRow("＋ 添加文件夹", null, "添加音乐文件夹", -2, null);
            addDir.Margin = new Thickness(10, 2, 10, 8);
            midStack.Children.Add(addDir);

            // ---- 底部：快捷键 / 设置 ----
            StackPanel foot = new StackPanel();
            Grid.SetRow(foot, 2);
            g.Children.Add(foot);

            Border sep = new Border();
            sep.Height = 1;
            sep.Background = P.SideLine;
            sep.Margin = new Thickness(18, 0, 18, 8);
            foot.Children.Add(sep);

            Border plRow = MakeSideRow("播放列表…", null, "打开或另存播放列表", -5, null);
            plRow.Margin = new Thickness(10, 0, 10, 2);
            foot.Children.Add(plRow);

            Border dupRow = MakeSideRow("查找重复…", null, "找出重复的歌曲", -6, null);
            dupRow.Margin = new Thickness(10, 0, 10, 8);
            foot.Children.Add(dupRow);

            Border sep2 = new Border();
            sep2.Height = 1;
            sep2.Background = P.SideLine;
            sep2.Margin = new Thickness(18, 0, 18, 8);
            foot.Children.Add(sep2);

            Border keysRow = MakeSideRow("快捷键  F1", null, null, -3, null);
            keysRow.Margin = new Thickness(10, 0, 10, 2);
            foot.Children.Add(keysRow);

            Border setRow = MakeSideRow("设置", null, null, -4, null);
            setRow.Margin = new Thickness(10, 0, 10, 12);
            foot.Children.Add(setRow);

            RefreshFolderRows();
            SyncSideRows();
            return bd;
        }

        // 左栏的小标题（音乐库 / 文件夹）
        private static TextBlock SideCaption(string text, Thickness margin)
        {
            TextBlock tb = new TextBlock();
            tb.Text = text;
            tb.FontSize = 10;
            tb.Foreground = P.SideSub;
            tb.Margin = margin;
            return tb;
        }


        private void AddSideRow(StackPanel host, string label, int kind, string folder)
        {
            Border b = MakeSideRow(label, "", null, kind, folder);
            b.Margin = new Thickness(10, 1, 10, 1);
            host.Children.Add(b);
        }

        // 一行左栏项：kind 0-5 = 视图，-1 = 文件夹，-2 = 添加文件夹，-3 = 快捷键，-4 = 设置
        private Border MakeSideRow(string label, string count, string tip, int kind, string folder)
        {
            Border b = new Border();
            b.Height = 32;
            b.CornerRadius = new CornerRadius(5);
            b.Background = Brushes.Transparent;
            b.Cursor = Cursors.Hand;
            if (!string.IsNullOrEmpty(tip)) b.ToolTip = tip;

            Grid g = new Grid();
            b.Child = g;

            Border bar = new Border();
            bar.Width = 3;
            bar.Height = 18;
            bar.CornerRadius = new CornerRadius(1.5);
            bar.Background = P.Accent;
            bar.HorizontalAlignment = HorizontalAlignment.Left;
            bar.Visibility = Visibility.Hidden;
            g.Children.Add(bar);

            TextBlock lb = new TextBlock();
            lb.Text = label;
            lb.FontSize = (kind <= -2) ? 11 : 12;
            lb.Foreground = (kind <= -2) ? ((kind == -2) ? P.SideSub : P.SideSub) : P.SideText;
            lb.VerticalAlignment = VerticalAlignment.Center;
            lb.Margin = new Thickness(14, 0, 0, 0);
            lb.TextTrimming = TextTrimming.CharacterEllipsis;
            g.Children.Add(lb);

            TextBlock ct = null;
            if (count != null)
            {
                ct = new TextBlock();
                ct.Text = count;
                ct.FontSize = 10;
                ct.Foreground = P.SideSub;
                ct.VerticalAlignment = VerticalAlignment.Center;
                ct.HorizontalAlignment = HorizontalAlignment.Right;
                ct.Margin = new Thickness(0, 0, 12, 0);
                g.Children.Add(ct);
            }

            SideRow row = new SideRow();
            row.Root = b;
            row.Bar = bar;
            row.Label = lb;
            row.Count = ct;
            row.Kind = kind;
            row.Folder = folder;

            if (kind >= 0 || kind == -1 || kind == -2 || kind == -3 || kind == -4)
            {
                if (kind >= 0 || kind == -1)
                    navItems.Add(row);      // 视图行 / 文件夹行的选中态统一刷
            }

            b.MouseEnter += delegate
            {
                row.Hover = true;
                if (row.Label != null && (kind <= -2)) row.Label.Foreground = P.Text;
                SyncSideRows();
            };
            b.MouseLeave += delegate
            {
                row.Hover = false;
                if (row.Label != null && (kind <= -2)) row.Label.Foreground = P.SideSub;
                SyncSideRows();
            };

            if (kind >= 0)
            {
                int k = kind;
                b.MouseLeftButtonUp += delegate { OnSideNavClick(k); };
            }
            else if (kind == -1)
            {
                string f = folder;
                b.MouseLeftButtonUp += delegate { ShowFolder(f); };
                b.ContextMenu = BuildFolderRowMenu(f);
            }
            else if (kind == -2)
            {
                b.MouseLeftButtonUp += delegate { OpenFolder(); };
            }
            else if (kind == -3)
            {
                b.MouseLeftButtonUp += delegate { ShowShortcuts(); };
            }
            else if (kind == -4)
            {
                b.MouseLeftButtonUp += delegate { ShowSettings(); };
            }
            else if (kind == -5)
            {
                b.MouseLeftButtonUp += delegate { ShowPlaylistMenu(b); };
            }
            else if (kind == -6)
            {
                b.MouseLeftButtonUp += delegate { ShowDuplicates(); };
            }

            return b;
        }

        private void OnSideNavClick(int kind)
        {
            if (kind == VkSongs) ShowAllSongs();
            else if (kind == VkAlbum) ShowAlbums();
            else if (kind == VkArtist)
            {
                SwitchView(VkArtist);
                ShowInfo("共 " + ArtistCount() + " 位歌手");
            }
            else if (kind == VkFav) ShowFav();
            else if (kind == VkRecent) ShowRecent();
            else if (kind == VkHistory) ShowHistory();
            else if (kind == VkHeat) ShowHeat();
        }

        // 左栏文件夹行的右键：从库里移除这个目录（只动内存和配置，磁盘上的文件一个不碰）
        private ContextMenu BuildFolderRowMenu(string dir)
        {
            ContextMenu cm = NewMenu();
            MenuItem mi = new MenuItem();
            mi.Header = "移除这个文件夹";
            mi.Foreground = P.Text;
            mi.Click += delegate { RemoveFolder(dir); };
            cm.Items.Add(mi);
            return cm;
        }

        // 点左栏某个目录：只留这个目录下的歌（跟专辑钻取一个路子，走 folderFilter）
        private void ShowFolder(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            folderFilter = dir;
            albumFilter = null;
            artistFilter = null;
            SwitchView(VkSongs);
            ShowInfo(MiddleEllipsis(dir, 42) + "：" + view.Count + " 首");
        }

        // 从库里移除一个目录：内存和 cfg 一起改，磁盘上的文件一个都不动
        private void RemoveFolder(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            if (!folders.Remove(dir)) return;

            string prefix = dir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            int removed = 0;
            for (int i = all.Count - 1; i >= 0; i--)
            {
                string p = all[i].FilePath;
                if (p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p, dir, StringComparison.OrdinalIgnoreCase))
                {
                    seen.Remove(p);
                    all.RemoveAt(i);
                    removed++;
                }
            }
            if (folderFilter != null &&
                (folderFilter.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(folderFilter, dir, StringComparison.OrdinalIgnoreCase)))
            {
                folderFilter = null;
            }

            RefreshFolderRows();
            RebuildView();
            SaveConfig();

            string name = Path.GetFileName(dir.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(name)) name = dir;
            ShowInfo("已移除文件夹：" + name + "（" + removed + " 首）");
        }
        // 目录变了整块重建（UpdateLibText 会叫）
        private void RefreshFolderRows()
        {
            if (folderStack == null) return;
            for (int i = navItems.Count - 1; i >= 0; i--)
            {
                if (navItems[i].Kind == -1) navItems.RemoveAt(i);
            }
            folderStack.Children.Clear();

            List<string> arr = new List<string>(folders);
            arr.Sort(StringComparer.CurrentCultureIgnoreCase);
            for (int i = 0; i < arr.Count; i++)
            {
                string dir = arr[i];
                string name = Path.GetFileName(dir.TrimEnd('\\', '/'));
                if (string.IsNullOrEmpty(name)) name = dir;          // 根目录这种取不到名字
                Border b = MakeSideRow(name, "0", dir, -1, dir);
                b.Margin = new Thickness(10, 1, 10, 1);
                folderStack.Children.Add(b);
            }
        }

        // 选中态 + 右侧数量：SyncViewButtons / UpdateLibText / 鼠标进出一律走这里
        private void SyncSideRows()
        {
            if (navItems == null) return;
            for (int i = 0; i < navItems.Count; i++)
            {
                SideRow r = navItems[i];
                if (r.Root == null) continue;

                bool sel;
                if (r.Kind >= 0)
                    sel = (folderFilter == null && r.Kind == viewKind);
                else
                    sel = (folderFilter != null && string.Equals(r.Folder, folderFilter, StringComparison.OrdinalIgnoreCase));

                r.Root.Background = sel ? P.SideHl : (r.Hover ? P.SideHover : Brushes.Transparent);
                if (r.Bar != null) r.Bar.Visibility = sel ? Visibility.Visible : Visibility.Hidden;
                if (r.Label != null) r.Label.Foreground = sel ? P.Text : P.SideText;

                if (r.Count != null)
                {
                    if (r.Kind == VkSongs) r.Count.Text = all.Count.ToString(CultureInfo.InvariantCulture);
                    else if (r.Kind == VkAlbum) r.Count.Text = AlbumCount().ToString(CultureInfo.InvariantCulture);
                    else if (r.Kind == VkArtist) r.Count.Text = ArtistCount().ToString(CultureInfo.InvariantCulture);
                    else if (r.Kind == VkFav) r.Count.Text = favSet.Count.ToString(CultureInfo.InvariantCulture);
                    else if (r.Kind == VkRecent) r.Count.Text = recent.Count.ToString(CultureInfo.InvariantCulture);
                    else if (r.Kind == VkHistory) r.Count.Text = history.Count.ToString(CultureInfo.InvariantCulture);
                    else if (r.Kind == VkHeat) r.Count.Text = HeatDayCount().ToString(CultureInfo.InvariantCulture);
                    else if (r.Kind == -1) r.Count.Text = FolderTrackCount(r.Folder).ToString(CultureInfo.InvariantCulture);
                }
            }
        }

        // 专辑墙块数：跟 BuildAlbumWall 一个口径（空专辑名算一块）
        private int AlbumCount()
        {
            HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < all.Count; i++)
                keys.Add(string.IsNullOrWhiteSpace(all[i].Album) ? "" : all[i].Album);
            return keys.Count;
        }

        private int ArtistCount()
        {
            HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < all.Count; i++) keys.Add(ArtistKey(all[i].Artist));
            return keys.Count;
        }

        // 歌手归并键：去首尾空白、全角 / 不换行空格按半角算、连续空白压一个、再做 NFKC。
        // 标签里同一个歌手常写成「周杰伦」「周杰伦 」「周杰伦\u3000」，不归一就会碎成两块
        private static string ArtistKey(string a)
        {
            if (string.IsNullOrWhiteSpace(a)) return "";
            string s = a.Replace('\u00A0', ' ').Replace('\u3000', ' ').Trim();
            // 标签里偶尔混进 BOM / 零宽字符（「﻿周杰伦」跟「周杰伦」就是这么分成两块的），直接去掉
            StringBuilder sb = new StringBuilder(s.Length);
            bool sp = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\uFEFF' || c == '\u200B' || c == '\u200C' || c == '\u200D' || c == '\u2060') continue;
                if (char.IsWhiteSpace(c)) { sp = true; continue; }
                if (sp && sb.Length > 0) sb.Append(' ');
                sp = false;
                sb.Append(c);
            }
            string r = sb.ToString();
            try { r = r.Normalize(NormalizationForm.FormKC); }
            catch { }
            return r;
        }

        private int FolderTrackCount(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return 0;
            string pre = dir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            int n = 0;
            for (int i = 0; i < all.Count; i++)
            {
                string fp = all[i].FilePath;
                if (fp != null && fp.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) n++;
            }
            return n;
        }

        private bool HasColMemory()
        {
            return colWidths != null && colWidths.Length >= 4 &&
                   colWidths[0] >= 20 && colWidths[1] >= 20 && colWidths[2] >= 20 && colWidths[3] >= 20;
        }

        // 重建列：最近视图把第三列换成「时间」（右对齐），历史视图另起六列（时间打头、没有 ♥、多一列听了多久）。
        // 普通列表始终 5 列，宽度记忆那一套不用改；历史那套不进 colw
        private void BuildColumns(bool recentCol, bool historyCol)
        {
            if (gv == null) return;
            histCols = historyCol;
            gv.Columns.Clear();
            if (historyCol)
            {
                gv.Columns.Add(MakeColumn("时间", "TimeText", 130, TextAlignment.Right, "Consolas", false));
                gv.Columns.Add(MakeColumn("标题", "Title", 300, TextAlignment.Left, null, true));
                gv.Columns.Add(MakeColumn("歌手", "Artist", 150, TextAlignment.Left));
                gv.Columns.Add(MakeColumn("专辑", "Album", 170, TextAlignment.Left));
                gv.Columns.Add(MakeColumn("听了", "ListenText", 60, TextAlignment.Right, "Consolas", false));
                gv.Columns.Add(MakeColumn("时长", "DurationText", 78, TextAlignment.Left, "Consolas", false));

                colHeaders = new string[] { "时间", "标题", "歌手", "专辑", "听了", "时长" };
                colFields = new string[] { "TimeText", "Title", "Artist", "Album", "ListenText", "Length" };
            }
            else
            {
                gv.Columns.Add(MakeColumn("标题", "Title", 360, TextAlignment.Left, null, true));
                gv.Columns.Add(MakeColumn("歌手", "Artist", 190, TextAlignment.Left));
                if (recentCol) gv.Columns.Add(MakeColumn("时间", "RecentText", 120, TextAlignment.Right, "Consolas", false));
                else gv.Columns.Add(MakeColumn("专辑", "Album", 230, TextAlignment.Left));
                gv.Columns.Add(MakeColumn("时长", "DurationText", 90, TextAlignment.Left, "Consolas", false));
                gv.Columns.Add(MakeColumn("♥", "FavText", 34, TextAlignment.Center));

                colHeaders = recentCol
                    ? new string[] { "标题", "歌手", "时间", "时长", "♥" }
                    : new string[] { "标题", "歌手", "专辑", "时长", "♥" };
                colFields = recentCol
                    ? new string[] { "Title", "Artist", "RecentTicks", "Length", "Fav" }
                    : new string[] { "Title", "Artist", "Album", "Length", "Fav" };
            }

            // 列宽记忆：监听每列 Width 变化，用户拖列头时记下来；程序自己改（FitColumns）用 settingCols 挡住
            for (int ci = 0; ci < gv.Columns.Count; ci++)
            {
                DependencyPropertyDescriptor desc =
                    DependencyPropertyDescriptor.FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn));
                desc.AddValueChanged(gv.Columns[ci], delegate
                {
                    // 历史视图那套列宽不进 colw：那是给普通列表存的记忆，混着用两边都乱
                    if (settingCols || histCols) return;
                    // 拖任意一列都把五列全量快照下来，保证「有记忆」时都是有效值
                    for (int j = 0; j < gv.Columns.Count && j < 5; j++)
                        colWidths[j] = gv.Columns[j].Width;
                    colCustom = true;
                });
            }
            FitColumns();
            UpdateHeaderGlyphs();
        }

        private void FitColumns()
        {
            if (gv == null) return;
            if (histCols ? gv.Columns.Count != 6 : gv.Columns.Count != 5) return;
            double w = list.ActualWidth - 26;
            if (w < 240) w = 240;

            // 历史视图：时间 / 标题 / 歌手 / 专辑 / 听了 / 时长。时间、听了、时长定宽，中间三列按比例分
            if (histCols)
            {
                double c0h = 128;
                double c4h = 62;      // 听了
                double c5h = 76;      // 时长
                double resth = w - c0h - c4h - c5h;
                if (resth < 240) resth = 240;
                double c1h = Math.Round(resth * 0.45);
                double c2h = Math.Round(resth * 0.26);
                double c3h = resth - c1h - c2h;
                if (Math.Abs(gv.Columns[0].Width - c0h) < 1) return;
                settingCols = true;
                try
                {
                    gv.Columns[0].Width = c0h;
                    gv.Columns[1].Width = c1h;
                    gv.Columns[2].Width = c2h;
                    gv.Columns[3].Width = c3h;
                    gv.Columns[4].Width = c4h;
                    gv.Columns[5].Width = c5h;
                }
                finally { settingCols = false; }
                return;
            }

            // 用户拖过列宽就先套用记忆，窗口变化不再按比例硬冲
            if (colCustom && HasColMemory())
            {
                settingCols = true;
                try
                {
                    for (int i = 0; i < 5; i++)
                    {
                        double v = (i == 4 && colWidths[4] < 20) ? 34 : colWidths[i];
                        gv.Columns[i].Width = v;
                    }
                }
                finally { settingCols = false; }
                return;
            }
            double heart = 34;                    // ♥ 列固定窄
            double rest = w - heart;
            double c0 = Math.Round(rest * 0.42);
            double c1 = Math.Round(rest * 0.22);
            double c2 = Math.Round(rest * 0.26);
            double c3 = Math.Round(rest - c0 - c1 - c2);
            if (c3 < 62) c3 = 62;
            if (Math.Abs(gv.Columns[0].Width - c0) < 1) return;
            settingCols = true;
            try
            {
                gv.Columns[0].Width = c0;
                gv.Columns[1].Width = c1;
                gv.Columns[2].Width = c2;
                gv.Columns[3].Width = c3;
                gv.Columns[4].Width = heart;
            }
            finally { settingCols = false; }
        }

        private static GridViewColumn MakeColumn(string header, string path, double width, TextAlignment align)
        {
            return MakeColumn(header, path, width, align, null, false);
        }

        // fontFamily 不给就用默认；playingBold 给真时，Playing 一变就把这格字体加粗（标题列用）
        private static GridViewColumn MakeColumn(string header, string path, double width, TextAlignment align,
                                                 string fontFamily, bool playingBold)
        {
            GridViewColumn c = new GridViewColumn();
            c.Header = header;
            c.Width = width;
            if (align == TextAlignment.Left && fontFamily == null && !playingBold)
            {
                c.DisplayMemberBinding = new Binding(path);
                return c;
            }
            // 右对齐 / 居中 / 指定字体 / 跟着 Playing 变粗，都得自己搭 CellTemplate
            FrameworkElementFactory tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetValue(TextBlock.TextProperty, new Binding(path));
            tb.SetValue(TextBlock.TextAlignmentProperty, align);
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            tb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            if (fontFamily != null) tb.SetValue(TextBlock.FontFamilyProperty, new FontFamily(fontFamily));
            DataTemplate dt = new DataTemplate();
            dt.VisualTree = tb;
            if (playingBold)
            {
                DataTrigger bold = new DataTrigger();
                bold.Binding = new Binding("Playing");
                bold.Value = true;
                bold.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
                dt.Triggers.Add(bold);
            }
            c.CellTemplate = dt;
            return c;
        }

        private TextBlock MakeTimeText(string text)
        {
            TextBlock t = new TextBlock();
            t.Text = text;
            t.Foreground = P.Sub;
            t.FontFamily = new FontFamily("Consolas");
            t.VerticalAlignment = VerticalAlignment.Center;
            t.Width = 46;
            t.TextAlignment = TextAlignment.Center;
            return t;
        }

        private Button MakeButton(string text, double width, double height)
        {
            Button b = new Button();
            b.Content = text;
            b.Width = width;
            b.Height = height;
            b.Foreground = P.Text;
            b.Background = P.Ctrl;
            b.BorderBrush = P.Border;
            b.BorderThickness = new Thickness(1);
            b.FontFamily = FontFamily;
            b.FontSize = 13;
            b.Cursor = Cursors.Hand;
            b.Focusable = false;
            b.Template = BuildButtonTemplate();
            return b;
        }

        private Button MakeGlyphButton(string glyph, double width)
        {
            Button b = MakeButton(glyph, width, 32);
            b.FontFamily = new FontFamily("Segoe UI Symbol");
            b.FontSize = 15;
            return b;
        }

        private static ControlTemplate BuildButtonTemplate()
        {
            ControlTemplate t = new ControlTemplate(typeof(Button));
            FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "Bd";
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            bd.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            t.VisualTree = bd;

            Trigger hover = new Trigger();
            hover.Property = UIElement.IsMouseOverProperty;
            hover.Value = true;
            hover.Setters.Add(new Setter(Border.BackgroundProperty, P.Hover, "Bd"));
            t.Triggers.Add(hover);

            Trigger press = new Trigger();
            press.Property = ButtonBase.IsPressedProperty;
            press.Value = true;
            press.Setters.Add(new Setter(Border.BackgroundProperty, P.Press, "Bd"));
            t.Triggers.Add(press);

            Trigger off = new Trigger();
            off.Property = UIElement.IsEnabledProperty;
            off.Value = false;
            off.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "Bd"));
            t.Triggers.Add(off);
            return t;
        }

        private static Style BuildItemStyle()
        {
            Style st = new Style(typeof(ListViewItem));
            st.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            st.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            st.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 3, 6, 3)));
            st.Setters.Add(new Setter(Control.ForegroundProperty, P.Text));
            st.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            st.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            st.Setters.Add(new Setter(Control.TemplateProperty, BuildItemTemplate()));

            Trigger hover = new Trigger();
            hover.Property = UIElement.IsMouseOverProperty;
            hover.Value = true;
            hover.Setters.Add(new Setter(Control.BackgroundProperty, P.RowHover));   // #232323，比选中态暗
            st.Triggers.Add(hover);

            // 选中排在悬停后面：两个都命中时选中的底色赢
            Trigger sel = new Trigger();
            sel.Property = ListBoxItem.IsSelectedProperty;
            sel.Value = true;
            sel.Setters.Add(new Setter(Control.BackgroundProperty, P.Sel));
            st.Triggers.Add(sel);
            return st;
        }

        private static ControlTemplate BuildItemTemplate()
        {
            ControlTemplate t = new ControlTemplate(typeof(ListViewItem));
            FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            bd.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            // 行内容外面套一层：左边 3px 竖线（正在播放时亮），右边还是原来那排单元格
            // Grid 的 ColumnDefinition 没法用 FrameworkElementFactory 建，这里用 DockPanel 顶替，效果一样
            FrameworkElementFactory dp = new FrameworkElementFactory(typeof(DockPanel));
            bd.AppendChild(dp);

            FrameworkElementFactory accent = new FrameworkElementFactory(typeof(Border));
            accent.Name = "Accent";
            accent.SetValue(FrameworkElement.WidthProperty, 3.0);
            accent.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            accent.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
            accent.SetValue(DockPanel.DockProperty, Dock.Left);
            accent.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
            dp.AppendChild(accent);

            FrameworkElementFactory rp = new FrameworkElementFactory(typeof(GridViewRowPresenter));
            Binding cols = new Binding("View.Columns");
            cols.RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ListView), 1);
            rp.SetValue(GridViewRowPresenterBase.ColumnsProperty, cols);
            rp.SetValue(GridViewRowPresenter.ContentProperty, new TemplateBindingExtension(ContentControl.ContentProperty));
            rp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            dp.AppendChild(rp);

            t.VisualTree = bd;

            // Playing 为真才亮竖线；用 DataTrigger，不在代码里逐行刷颜色
            SolidColorBrush accentBrush = new SolidColorBrush(Color.FromRgb(0x4F, 0xC3, 0xD9));
            accentBrush.Freeze();
            DataTrigger playing = new DataTrigger();
            playing.Binding = new Binding("Playing");
            playing.Value = true;
            playing.Setters.Add(new Setter(Border.BackgroundProperty, accentBrush, "Accent"));
            t.Triggers.Add(playing);
            return t;
        }

        private static Style BuildHeaderStyle()
        {
            Style st = new Style(typeof(GridViewColumnHeader));
            st.Setters.Add(new Setter(Control.ForegroundProperty, P.Sub));
            st.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Normal));
            st.Setters.Add(new Setter(Control.TemplateProperty, BuildHeaderTemplate()));
            return st;
        }

        private static ControlTemplate BuildHeaderTemplate()
        {
            ControlTemplate t = new ControlTemplate(typeof(GridViewColumnHeader));
            FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.BackgroundProperty, P.Bar);
            bd.SetValue(Border.BorderBrushProperty, P.Border);
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 1));
            bd.SetValue(Border.PaddingProperty, new Thickness(8, 6, 8, 6));

            FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);

            t.VisualTree = bd;
            return t;
        }

        // ============================ 播放引擎 ============================
        private void HookPlayer()
        {
            player.MediaOpened += delegate
            {
                try
                {
                    TimeSpan d = TimeSpan.Zero;
                    if (player.NaturalDuration.HasTimeSpan)
                    {
                        d = player.NaturalDuration.TimeSpan;
                        if (d.TotalSeconds > 0)
                        {
                            progSlider.Maximum = d.TotalSeconds;
                            totalTime.Text = Track.Fmt(d);
                            if (current != null) current.SetLength(d);
                        }
                    }
                    // 恢复上次位置：MediaOpened 后、Play 前设 Position，别让出声从 0 开始
                    if (pendingSeek >= 0)
                    {
                        double p = pendingSeek;
                        pendingSeek = -1;
                        if (d.TotalSeconds > 0 && p > d.TotalSeconds) p = d.TotalSeconds;
                        if (p < 0) p = 0;
                        try { player.Position = TimeSpan.FromSeconds(p); }
                        catch { }
                        progSlider.Value = p;
                        curTime.Text = Track.Fmt(TimeSpan.FromSeconds(p));
                    }
                    if (wantPlay)
                    {
                        player.Play();
                        playing = true;
                    }
                    UpdatePlayGlyph();
                    // 真开出来了：把之前那条「播放失败」盖掉，别让迟到的事件挂在状态栏
                    if (current != null)
                        ShowInfo(string.IsNullOrEmpty(current.Artist) ? current.Title : current.Artist + " · " + current.Title);
                    mediaOpened = true;
                }
                catch
                {
                }
            };

            player.MediaEnded += delegate
            {
                if (switching) return;
                HandleEnded();
            };

            player.MediaFailed += delegate(object s, ExceptionEventArgs e)
            {
                // 已经放出声音了，说明这次失败事件是上一次 Open 迟到的那颗，别去覆盖正常状态
                if (mediaOpened) return;
                playing = false;
                wantPlay = false;
                UpdatePlayGlyph();
                Track failed = current;
                string name = failed != null ? failed.Title : "音频";
                bool fromCache = openFromCache;
                openFromCache = false;

                // 扩展名骗人：嗅一下真实格式，Media Foundation 不认的转一份再放
                if (failed != null && !fromCache && !string.IsNullOrEmpty(failed.FilePath))
                {
                    string fmt = Tagger.SniffFormat(failed.FilePath);
                    string ext = Path.GetExtension(failed.FilePath).TrimStart('.').ToLowerInvariant();
                    // 扩展名骗人也要转：MF 会照扩展名挑解析器，.mp3 里装 FLAC 一样打不开
                    bool extLies = fmt.Length > 0 && ext.Length > 0
                        && !string.Equals(fmt, ext, StringComparison.OrdinalIgnoreCase)
                        && !(fmt == "m4a" && (ext == "mp4" || ext == "aac"))
                        && !(fmt == "wma" && ext == "asf")
                        && !(fmt == "mp3" && ext == "mpga");
                    if (fmt.Length > 0 && (!Tagger.FormatPlayable(fmt) || extLies))
                    {
                        if (autoConvert && !converting.Contains(failed.FilePath))
                        {
                            failed.Playing = false;          // 先别在列表上留亮线，转完 PlayTrack 会重新点亮
                            ShowInfo("实际格式是 " + fmt.ToUpperInvariant() + "，正在转一份能播的");
                            ConvertAndPlay(failed);
                            return;
                        }
                        ShowError("播放失败：" + name + "（WPF 不认这种格式：" + fmt.ToUpperInvariant() + "，设置里可以打开自动转换）");
                        return;
                    }
                }

                string msg = (e != null && e.ErrorException != null) ? e.ErrorException.Message : "未知错误";
                ShowError("播放失败：" + name + "（" + msg + "）");
            };

            timer = new DispatcherTimer();
            timer.Interval = TimeSpan.FromMilliseconds(250);
            timer.Tick += delegate { OnTick(); };
            timer.Start();
        }

        private void OnTick()
        {
            PumpWatch();      // 文件夹有变动：攒够 2 秒再重扫，事件线程里不碰磁盘
            PumpDeskLyric();  // 桌面歌词：只读 curLyricIdx 那一行，不重新解析

            // 睡眠定时：到点暂停，不依赖 current（没在放歌也能到点清状态）
            if (sleepAt.HasValue && DateTime.Now >= sleepAt.Value)
            {
                sleepAt = null;
                UpdateSleepButton();
                if (playing)
                {
                    try { player.Pause(); }
                    catch { }
                    playing = false;
                    wantPlay = false;
                    UpdatePlayGlyph();
                }
                ShowInfo("定时到了，已暂停");
            }

            if (current == null || dragSeek) return;
            if (!player.NaturalDuration.HasTimeSpan) return;
            double dur = player.NaturalDuration.TimeSpan.TotalSeconds;
            if (dur <= 0) return;
            if (Math.Abs(progSlider.Maximum - dur) > 0.5) progSlider.Maximum = dur;
            double pos = player.Position.TotalSeconds;
            if (pos < 0) pos = 0;
            if (pos > dur) pos = dur;
            progSlider.Value = pos;
            curTime.Text = Track.Fmt(TimeSpan.FromSeconds(pos));
            UpdateLyrics(pos);
        }

        private void EndDragSeek()
        {
            dragSeek = false;
            SeekTo(progSlider.Value);
        }

        private void SeekTo(double seconds)
        {
            if (current == null) return;
            if (!player.NaturalDuration.HasTimeSpan) return;
            double dur = player.NaturalDuration.TimeSpan.TotalSeconds;
            if (seconds < 0) seconds = 0;
            if (seconds > dur) seconds = dur;
            try { player.Position = TimeSpan.FromSeconds(seconds); }
            catch { return; }
            progSlider.Value = seconds;
            curTime.Text = Track.Fmt(TimeSpan.FromSeconds(seconds));
            UpdateLyrics(seconds);
        }

        private void SeekBy(double delta)
        {
            if (current == null) return;
            if (!player.NaturalDuration.HasTimeSpan) return;
            SeekTo(player.Position.TotalSeconds + delta);
        }

        private void TogglePlay()
        {
            if (current == null)
            {
                Track start = resumeTrack != null ? resumeTrack : (view.Count > 0 ? view[0] : null);
                if (start != null) PlayTrack(start);
                return;
            }
            if (playing)
            {
                player.Pause();
                playing = false;
                wantPlay = false;
                PauseSession();                  // 停表
            }
            else
            {
                player.Play();
                playing = true;
                wantPlay = true;
                ResumeSession();                 // 接着累
            }
            UpdatePlayGlyph();
        }

        private void PlayTrack(Track t)
        {
            if (t == null) return;
            EndSession();                       // 先把上一遍的时长结算掉（同一首再点一次也算新的一遍）
            switching = true;
            try { player.Close(); }
            catch { }
            // 列表里那个「正在播放」标记跟着走：旧的下、新的上
            if (current != null && !ReferenceEquals(current, t)) current.Playing = false;
            current = t;
            t.Playing = true;
            wantPlay = true;
            dragSeek = false;
            RecordHistory(t);                    // 听歌历史：每次一条（不去重），落盘跟着 RecordRecent 一起
            BeginSession(history.Count > 0 ? history[0] : null);   // 计时从这一刻起，落在刚插进去的那条上
            RecordRecent(t);                     // 最近播放：置顶 + 落盘
            // 恢复上次位置：只有 resumeTrack 命中才补 seek，且只补一次
            if (resumeTrack != null && string.Equals(resumeTrack.FilePath, t.FilePath, StringComparison.OrdinalIgnoreCase))
                pendingSeek = resumePos;
            else
                pendingSeek = -1;
            resumeTrack = null;
            progSlider.Value = 0;
            curTime.Text = "00:00";
            totalTime.Text = t.HasLength ? Track.Fmt(t.Length) : "00:00";
            LoadLyrics(t);
            LoadCover(t);
            try
            {
                // 转换过的文件：这一次 Open 指到缓存那份，Track.FilePath 不动（列表里还是原路径）
                string openPath = playOverride != null ? playOverride : t.FilePath;
                openFromCache = playOverride != null;
                playOverride = null;
                mediaOpened = false;
                player.Open(new Uri(openPath, UriKind.Absolute));
                // 归一化：每首单独的增益（转码产物不参与，按原文件算的不适用）
                double g = (normalizeOn && !openFromCache) ? GainFor(t.FilePath) : 0;
                player.Volume = Math.Max(0.0, Math.Min(1.0, (volSlider.Value / 100.0) * Math.Pow(10, g / 20.0)));
                player.SpeedRatio = speed;   // Open 会把倍速冲回 1.0，这里补上
                player.Play();
                playing = true;
                UpdatePlayGlyph();
                ShowInfo(string.IsNullOrEmpty(t.Artist) ? t.Title : t.Artist + " · " + t.Title);
            }
            catch (Exception ex)
            {
                playing = false;
                wantPlay = false;
                t.Playing = false;               // 打不开就当没在播，别在列表上留一条亮线
                EndSession();                    // 没真放起来，这遍不足 0.5 秒，秒数还是「未知」
                UpdatePlayGlyph();
                ShowError("打不开文件：" + MiddleEllipsis(t.FilePath, 42) + "（" + ex.Message + "）");
            }
            switching = false;
            if (view.Contains(t))
            {
                list.SelectedItem = t;
                list.ScrollIntoView(t);
            }
        }

        private void HandleEnded()
        {
            if (mode == 2)
            {
                try
                {
                    player.Position = TimeSpan.Zero;
                    player.Play();
                    playing = true;
                    wantPlay = true;
                    UpdatePlayGlyph();
                }
                catch
                {
                }
                EndSession();                    // 这一遍到头了，先结算
                RecordHistory(current);          // 单曲循环：重播一遍就是一条流水
                BeginSession(history.Count > 0 ? history[0] : null);   // 重播那条重新起表
                SaveConfig();
                return;
            }
            Next(true);
        }

        private IList<Track> PlayOrder()
        {
            if (view.Count > 0) return view;
            return all;
        }

        private int IndexOfCurrent(IList<Track> src)
        {
            if (current == null) return -1;
            for (int i = 0; i < src.Count; i++)
            {
                if (string.Equals(src[i].FilePath, current.FilePath, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        private void Next(bool auto)
        {
            // 插队队列优先：拿一首、丢掉、直接放，模式逻辑完全不参与
            while (queue.Count > 0)
            {
                Track q = queue[0];
                queue.RemoveAt(0);
                if (q == null) continue;
                if (!all.Contains(q)) continue;            // 已经从库里移除的，丢掉继续取下一条
                if (current != null && (ReferenceEquals(current, q)
                    || string.Equals(current.FilePath, q.FilePath, StringComparison.OrdinalIgnoreCase)))
                    continue;                              // 正好是正在播的那首：忽略，别重新打开
                PlayTrack(q);
                return;
            }

            IList<Track> src = PlayOrder();
            int n = src.Count;
            if (n == 0) return;
            int i = IndexOfCurrent(src);
            int next;

            if (mode == 3)
            {
                if (n <= 1) next = 0;
                else
                {
                    string curKey = TrackKey(current);
                    int tries = 0;
                    do
                    {
                        next = rnd.Next(n);
                        tries++;
                    }
                    while (tries < 20 && (next == i || string.Equals(TrackKey(src[next]), curKey, StringComparison.OrdinalIgnoreCase)));
                }
            }
            else if (i < 0) next = 0;
            else if (i + 1 < n) next = i + 1;
            else
            {
                if (mode == 0 && auto)
                {
                    EndSession();                        // 顺序播放到头：这一遍的时长照样算
                    try { player.Stop(); }
                    catch { }
                    playing = false;
                    wantPlay = false;
                    if (current != null) current.Playing = false;
                    current = null;
                    UpdatePlayGlyph();
                    progSlider.Value = 0;
                    curTime.Text = "00:00";
                    totalTime.Text = "00:00";
                    ShowInfo("列表播放完毕");
                    return;
                }
                next = 0;
            }
            PlayTrack(src[next]);
        }

        private void Prev()
        {
            IList<Track> src = PlayOrder();
            int n = src.Count;
            if (n == 0) return;
            int i = IndexOfCurrent(src);
            int p = i <= 0 ? n - 1 : i - 1;
            PlayTrack(src[p]);
        }

        private static string TrackKey(Track t)
        {
            string title = t == null ? "" : (t.Title == null ? "" : t.Title);
            string artist = t == null ? "" : (t.Artist == null ? "" : t.Artist);
            return (title + "|" + artist).Trim();
        }

        private void SetVolume(double v)
        {
            if (v < 0) v = 0;
            if (v > 100) v = 100;
            volSlider.Value = v;
        }

        private void UpdatePlayGlyph()
        {
            if (playBtn != null) playBtn.Content = playing ? "⏸" : "▶";
            UpdateNowPlaying();
            SyncTrayMenu();
        }

        // 播放条左边那两行：没在播就「未在播放」+ 空歌手
        private void UpdateNowPlaying()
        {
            if (npTitle == null) return;
            if (current == null)
            {
                npTitle.Text = "未在播放";
                npArtist.Text = "";
                npTitle.ToolTip = null;
                return;
            }
            string title = current.Title;
            if (string.IsNullOrEmpty(title))
            {
                try { title = Path.GetFileNameWithoutExtension(current.FilePath); }
                catch { title = ""; }
            }
            npTitle.Text = title;
            npArtist.Text = current.Artist == null ? "" : current.Artist;
            npTitle.ToolTip = string.IsNullOrEmpty(current.Artist) ? title : current.Artist + " · " + title;
        }

        private void UpdateModeButton()
        {
            if (mode < 0 || mode > 3) mode = 1;
            if (modeBtn != null)
            {
                modeBtn.Content = ModeGlyph(mode);
                modeBtn.ToolTip = "播放模式：" + ModeNames[mode] + "（点击切换）";
            }
        }

        // 模式图标：➡ 顺序 / 🔁 列表循环 / 🔂 单曲 / 🔀 随机（这套 WPF 里能画出来，实测过不是豆腐块）
        private static string ModeGlyph(int m)
        {
            if (m == 0) return "➡";
            if (m == 2) return "🔂";
            if (m == 3) return "🔀";
            return "🔁";
        }

        // ============================ 倍速 ============================
        private static string SpeedText(double v)
        {
            return v.ToString("0.0#", CultureInfo.InvariantCulture) + "×";
        }

        private void ShowSpeedMenu(FrameworkElement anchor)
        {
            ContextMenu cm = NewMenu();
            cm.Background = P.Bar;
            cm.Foreground = P.Text;
            cm.BorderBrush = P.Border;
            for (int i = 0; i < Speeds.Length; i++)
            {
                double v = Speeds[i];
                MenuItem mi = new MenuItem();
                mi.Header = SpeedText(v);
                mi.Foreground = P.Text;
                mi.IsCheckable = true;
                mi.IsChecked = Math.Abs(speed - v) < 0.001;
                mi.Click += delegate { SetSpeed(v); };
                cm.Items.Add(mi);
            }
            cm.PlacementTarget = anchor;
            cm.Placement = PlacementMode.Top;
            cm.IsOpen = true;
        }

        private void SetSpeed(double v)
        {
            speed = v;
            try { player.SpeedRatio = v; }
            catch { }
            if (speedBtn != null) speedBtn.Content = SpeedText(v);
            ShowInfo("倍速 " + SpeedText(v));
        }

        // ============================ 睡眠定时 ============================
        private string SleepButtonText()
        {
            if (!sleepAt.HasValue) return "定时";
            TimeSpan left = sleepAt.Value - DateTime.Now;
            if (left.TotalMinutes <= 0) return "定时";
            double min = left.TotalMinutes;
            if (min < 60) return "定时 " + ((int)Math.Round(min)).ToString(CultureInfo.InvariantCulture) + " 分";
            double h = min / 60.0;
            string hs = Math.Abs(h - Math.Floor(h)) < 0.001
                ? ((int)h).ToString(CultureInfo.InvariantCulture)
                : h.ToString("0.0", CultureInfo.InvariantCulture);
            return "定时 " + hs + " 时";
        }

        private void UpdateSleepButton()
        {
            if (sleepBtn != null) sleepBtn.Content = SleepButtonText();
        }

        private void ShowSleepMenu(FrameworkElement anchor)
        {
            ContextMenu cm = NewMenu();
            cm.Background = P.Bar;
            cm.Foreground = P.Text;
            cm.BorderBrush = P.Border;
            for (int i = 0; i < SleepMins.Length; i++)
            {
                int m = SleepMins[i];
                MenuItem mi = new MenuItem();
                mi.Header = m + " 分钟";
                mi.Foreground = P.Text;
                mi.IsCheckable = true;
                mi.IsChecked = sleepAt.HasValue && Math.Abs((sleepAt.Value - DateTime.Now).TotalMinutes - m) < 0.5;
                mi.Click += delegate { SetSleep(m); };
                cm.Items.Add(mi);
            }
            cm.Items.Add(new Separator());
            MenuItem off = new MenuItem();
            off.Header = "关闭定时";
            off.Foreground = P.Text;
            off.IsCheckable = true;
            off.IsChecked = !sleepAt.HasValue;
            off.Click += delegate { ClearSleep(); };
            cm.Items.Add(off);
            cm.PlacementTarget = anchor;
            cm.Placement = PlacementMode.Top;
            cm.IsOpen = true;
        }

        private void SetSleep(int minutes)
        {
            sleepAt = DateTime.Now.AddMinutes(minutes);
            UpdateSleepButton();
            ShowInfo("已设定时 " + minutes + " 分钟");
        }

        private void ClearSleep()
        {
            sleepAt = null;
            UpdateSleepButton();
            ShowInfo("已关闭定时");
        }

        // ============================ 迷你模式 ============================
        private void ToggleMini()
        {
            if (mini)
            {
                mini = false;
                ApplyMiniVisual(false);
            }
            else
            {
                mini = true;
                restoreHeight = Height;      // 记还原前高度
                ApplyMiniVisual(true);
            }
            SaveConfig();
        }

        private void ApplyMiniVisual(bool toMini)
        {
            if (top == null || host == null || root == null) return;
            if (toMini)
            {
                top.Visibility = Visibility.Collapsed;
                host.Visibility = Visibility.Collapsed;
                if (sideBar != null) sideBar.Visibility = Visibility.Collapsed;     // 左栏整块收起，Auto 列跟着归零
                root.RowDefinitions[1].Height = new GridLength(0, GridUnitType.Auto);    // 列表
                MinWidth = 420;
                MinHeight = 0;
                double ch = chromeH > 0 ? chromeH : 32;
                double bh = barH > 20 ? barH : 96;
                Height = ch + bh + 2;
                if (miniBtn != null) miniBtn.Content = "▴";
            }
            else
            {
                top.Visibility = Visibility.Visible;
                host.Visibility = Visibility.Visible;
                if (sideBar != null) sideBar.Visibility = Visibility.Visible;
                root.RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
                MinWidth = 1000;
                MinHeight = 460;
                Height = restoreHeight > 100 ? restoreHeight : 680;
                if (miniBtn != null) miniBtn.Content = "▾";
                SyncViewButtons();                       // 退出迷你按当前视图把批量按钮放回来
            }
        }

        // ============================ 桌面歌词 ============================
        // 文字不重新解析歌词：UpdateLyrics 已经算好 curLyricIdx，这里只读那一行
        private void SetDeskLyric(bool on)
        {
            if (syncingTray) return;
            if (on) ShowDeskLyric();
            else HideDeskLyric();
            if (trayDeskItem != null) trayDeskItem.Checked = deskLyricOn;
            SaveConfig();
            ShowInfo(deskLyricOn ? "桌面歌词：开" : "桌面歌词：关");
        }

        private void ShowDeskLyric()
        {
            if (deskWin != null)
            {
                try
                {
                    deskWin.Show();
                    deskWin.Topmost = true;
                    deskLyricOn = true;
                    deskShown = "";
                    if (deskText != null) deskText.FontSize = deskFont;   // 字号可能在关着的时候被菜单改过
                    PumpDeskLyric();
                }
                catch { }
                return;
            }
            try
            {
                Window w = new Window();
                w.Title = "WhalePlayer 桌面歌词";
                w.WindowStyle = WindowStyle.None;
                w.AllowsTransparency = true;
                w.Background = Brushes.Transparent;
                w.Topmost = true;
                w.ShowInTaskbar = false;
                w.ResizeMode = ResizeMode.NoResize;
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.SizeToContent = SizeToContent.WidthAndHeight;   // 字号一变窗跟着长，别把字裁掉
                Rect wa = SystemParameters.WorkArea;
                w.MaxWidth = wa.Width;

                Border bd = new Border();
                SolidColorBrush bg = new SolidColorBrush(Color.FromArgb(0xCC, 0, 0, 0));
                bg.Freeze();
                bd.Background = bg;
                bd.CornerRadius = new CornerRadius(8);
                bd.Padding = new Thickness(12, 6, 12, 6);

                TextBlock tb = new TextBlock();
                tb.FontSize = deskFont;
                tb.FontFamily = FontFamily;
                tb.Foreground = P.Text;
                tb.TextAlignment = TextAlignment.Center;
                tb.VerticalAlignment = VerticalAlignment.Center;
                tb.TextWrapping = TextWrapping.Wrap;                       // 一行超出工作区 80% 就折
                tb.TextTrimming = TextTrimming.None;
                tb.MaxWidth = wa.Width * 0.8;
                tb.MaxHeight = Math.Ceiling(deskFont * 1.45) * 2 + 6;      // 最多两行
                tb.Text = "♪ WhalePlayer";
                bd.Child = tb;

                w.Content = bd;
                w.MouseLeftButtonDown += delegate { try { w.DragMove(); } catch { } };
                w.MouseRightButtonUp += delegate { ShowDeskMenu(w); };
                w.MouseWheel += delegate(object s, MouseWheelEventArgs e)
                {
                    if (e.Delta == 0) return;
                    SetDeskFont(deskFont + (e.Delta > 0 ? 2 : -2));
                    e.Handled = true;
                };
                w.LocationChanged += delegate
                {
                    if (deskPlacing || !ReferenceEquals(deskWin, w)) return;
                    deskPosL = w.Left;
                    deskPosT = w.Top;
                    deskPosSet = true;
                    ScheduleDeskSave();               // 拖完别立刻写盘，300ms 收口
                };
                w.SizeChanged += delegate
                {
                    if (!ReferenceEquals(deskWin, w)) return;
                    ClampDeskWin(w);                  // 字号变大把窗挤出屏幕就往回拉
                };
                w.Loaded += delegate
                {
                    if (!ReferenceEquals(deskWin, w)) return;
                    deskPlacing = true;
                    try
                    {
                        if (deskPosSet)
                        {
                            w.Left = deskPosL;
                            w.Top = deskPosT;
                        }
                        else
                        {
                            PlaceDeskDefault(w);
                        }
                        ClampDeskWin(w);
                    }
                    finally
                    {
                        deskPlacing = false;
                    }
                };

                deskText = tb;
                deskWin = w;
                deskShown = "";
                w.Show();
                deskLyricOn = true;
                PumpDeskLyric();
            }
            catch (Exception ex)
            {
                deskWin = null;
                deskText = null;
                deskLyricOn = false;
                ShowError("桌面歌词打不开：" + ex.Message);
            }
        }

        // 底部居中（没存过位置 / 恢复默认都用这个）
        private static void PlaceDeskDefault(Window w)
        {
            Rect wa = SystemParameters.WorkArea;
            double ww = w.ActualWidth > 0 ? w.ActualWidth : 640;
            double wh = w.ActualHeight > 0 ? w.ActualHeight : 76;
            w.Left = wa.Left + (wa.Width - ww) / 2;
            w.Top = wa.Bottom - wh - 60;
        }

        // 窗被挤到屏幕外就拉回来（只动越界的那一边）
        private void ClampDeskWin(Window w)
        {
            if (w == null) return;
            Rect wa = SystemParameters.WorkArea;
            double ww = w.ActualWidth > 0 ? w.ActualWidth : 640;
            double wh = w.ActualHeight > 0 ? w.ActualHeight : 76;
            double l = w.Left, t = w.Top;
            if (l + ww > wa.Right) l = wa.Right - ww;
            if (l < wa.Left) l = wa.Left;
            if (t + wh > wa.Bottom) t = wa.Bottom - wh;
            if (t < wa.Top) t = wa.Top;
            if (Math.Abs(l - w.Left) < 0.5 && Math.Abs(t - w.Top) < 0.5) return;
            deskPlacing = true;
            try { w.Left = l; w.Top = t; }
            finally { deskPlacing = false; }
        }

        // 字号：夹到 14–64，窗会按 SizeToContent 自己长
        private void SetDeskFont(double v)
        {
            if (v < 14) v = 14;
            if (v > 64) v = 64;
            if (Math.Abs(v - deskFont) < 0.01) return;
            deskFont = v;
            if (deskText != null)
            {
                deskText.FontSize = v;
                deskText.MaxHeight = Math.Ceiling(v * 1.45) * 2 + 6;
            }
            if (deskWin != null) ClampDeskWin(deskWin);
            ScheduleDeskSave();
            ShowInfo("桌面歌词字号 " + ((int)Math.Round(deskFont)).ToString(CultureInfo.InvariantCulture));
        }

        // 位置 / 字号变了：攒 300ms 再写一次 cfg
        private void ScheduleDeskSave()
        {
            if (deskSaveTimer == null)
            {
                deskSaveTimer = new DispatcherTimer();
                deskSaveTimer.Interval = TimeSpan.FromMilliseconds(300);
                deskSaveTimer.Tick += delegate
                {
                    deskSaveTimer.Stop();
                    SaveConfig();
                };
            }
            deskSaveTimer.Stop();
            deskSaveTimer.Start();
        }

        private void ShowDeskMenu(Window w)
        {
            ContextMenu cm = NewMenu();
            cm.Background = P.Bar;
            cm.Foreground = P.Text;
            cm.BorderBrush = P.Border;

            double[] sizes = { 20, 26, 34, 44 };
            string[] names = { "小 20", "中 26", "大 34", "特大 44" };
            for (int i = 0; i < sizes.Length; i++)
            {
                double fs = sizes[i];
                MenuItem mi = new MenuItem();
                mi.Header = names[i];
                mi.Foreground = P.Text;
                mi.IsCheckable = true;
                mi.IsChecked = Math.Abs(deskFont - fs) < 0.01;
                mi.Click += delegate { SetDeskFont(fs); };
                cm.Items.Add(mi);
            }
            cm.Items.Add(new Separator());

            MenuItem miReset = new MenuItem();
            miReset.Header = "恢复默认位置";
            miReset.Foreground = P.Text;
            miReset.Click += delegate
            {
                deskPosSet = false;
                deskPlacing = true;
                try { PlaceDeskDefault(w); }
                finally { deskPlacing = false; }
                ScheduleDeskSave();
                ShowInfo("桌面歌词回到默认位置");
            };

            MenuItem miClose = new MenuItem();
            miClose.Header = "关闭桌面歌词";
            miClose.Foreground = P.Text;
            miClose.Click += delegate { SetDeskLyric(false); };

            cm.Items.Add(miReset);
            cm.Items.Add(miClose);
            cm.PlacementTarget = w;
            cm.Placement = PlacementMode.MousePoint;
            cm.IsOpen = true;
        }

        private void HideDeskLyric()
        {
            CaptureDeskPos();                 // 关之前把最后的位置记进字段（写盘交给调用方，别在这儿抢一次）
            deskLyricOn = false;
            if (deskWin != null)
            {
                try { deskWin.Close(); }
                catch { }
            }
            deskWin = null;
            deskText = null;
            deskShown = "";
            if (trayDeskItem != null) trayDeskItem.Checked = false;
        }

        // 窗现在在哪就记到字段里，越界的不要
        private void CaptureDeskPos()
        {
            if (deskWin == null) return;
            try
            {
                double l = deskWin.Left, t = deskWin.Top;
                double ww = deskWin.ActualWidth > 0 ? deskWin.ActualWidth : 640;
                double wh = deskWin.ActualHeight > 0 ? deskWin.ActualHeight : 76;
                if (IsDeskPosOk(l, t, ww, wh)) { deskPosL = l; deskPosT = t; deskPosSet = true; }
            }
            catch { }
        }

        private void PumpDeskLyric()
        {
            if (!deskLyricOn || deskWin == null || deskText == null) return;
            string t = DeskLyricText();
            if (t == deskShown) return;
            deskShown = t;
            deskText.Text = t;
        }

        private string DeskLyricText()
        {
            if (lyrics != null && curLyricIdx >= 0 && curLyricIdx < lyrics.Count)
            {
                string line = lyrics[curLyricIdx].Text;
                if (line != null && line.Trim().Length > 0) return line.Trim();
            }
            if (current != null)
            {
                string name = string.IsNullOrEmpty(current.Artist)
                    ? current.Title
                    : (current.Title ?? "") + " - " + current.Artist;
                return "♪ " + name;
            }
            return "♪ WhalePlayer";
        }

        // ============================ 开机自启 ============================
        private const string RunKeyPath = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
        private const string RunValueName = "WhalePlayer";

        private static bool IsAutoRunOn()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath))
                {
                    if (k == null) return false;
                    string v = k.GetValue(RunValueName) as string;
                    if (string.IsNullOrEmpty(v)) return false;
                    // 指着别的目录（搬过家）就当没开，免得每次开机去开一个不存在的 exe
                    return v.IndexOf(ExePath, StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch
            {
                return false;
            }
        }

        private void SetAutoRun(bool on)
        {
            if (syncingTray) return;
            if (on)
            {
                try
                {
                    using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                    {
                        if (k == null)
                        {
                            autoRunOn = false;
                            ShowError("开机自启设置失败");
                            RefreshAutoRunItem();
                            return;
                        }
                        k.SetValue(RunValueName, "\"" + ExePath + "\"");
                    }
                    autoRunOn = true;
                    ShowInfo("已开启开机自启 · 程序搬家后要重新勾一次");
                }
                catch
                {
                    autoRunOn = false;
                    ShowError("开机自启设置失败");
                }
            }
            else
            {
                try
                {
                    using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                    {
                        if (k != null) k.DeleteValue(RunValueName, false);
                    }
                    autoRunOn = false;
                    ShowInfo("已关闭开机自启");
                }
                catch
                {
                    ShowError("开机自启设置失败");
                }
            }
            RefreshAutoRunItem();
        }

        private void RefreshAutoRunItem()
        {
            autoRunOn = IsAutoRunOn();
            if (trayAutoRunItem == null) return;
            syncingTray = true;
            try { trayAutoRunItem.Checked = autoRunOn; }
            finally { syncingTray = false; }
        }

        // ============================ 托盘 ============================
        private void BuildTray()
        {
            try
            {
                // 图标：exe 自己的 → 系统默认 → 没有就不建（绝不为了图标崩启动）
                System.Drawing.Icon ico = null;
                try
                {
                    string exe = ExePath;
                    if (File.Exists(exe)) ico = System.Drawing.Icon.ExtractAssociatedIcon(exe);
                }
                catch { ico = null; }
                if (ico != null)
                {
                    trayIconOwned = true;
                }
                else
                {
                    try
                    {
                        ico = System.Drawing.SystemIcons.Application;
                        trayIconOwned = false;      // 系统共享的图标不能 Dispose
                    }
                    catch { ico = null; }
                }
                if (ico == null) return;
                trayIcon = ico;

                trayMenu = new System.Windows.Forms.ContextMenuStrip();
                trayMenu.Font = new System.Drawing.Font("Microsoft YaHei UI", 9f);
                trayMenu.BackColor = D(P.Bar);
                trayMenu.ForeColor = D(P.Text);
                trayMenu.ShowCheckMargin = true;    // 给勾选项留列
                trayMenu.ShowImageMargin = false;
                trayMenu.Renderer = new DarkMenuRenderer();
                trayMenu.Opening += delegate { SyncTrayMenu(); };

                System.Windows.Forms.ToolStripMenuItem showItem =
                    new System.Windows.Forms.ToolStripMenuItem("显示主窗口");
                showItem.Click += delegate { ShowMainWindow(); };

                trayPlayItem = new System.Windows.Forms.ToolStripMenuItem("播放");
                trayPlayItem.Click += delegate { TogglePlay(); SyncTrayMenu(); };

                System.Windows.Forms.ToolStripMenuItem prevItem =
                    new System.Windows.Forms.ToolStripMenuItem("上一首");
                prevItem.Click += delegate { Prev(); SyncTrayMenu(); };

                System.Windows.Forms.ToolStripMenuItem nextItem =
                    new System.Windows.Forms.ToolStripMenuItem("下一首");
                nextItem.Click += delegate { Next(false); SyncTrayMenu(); };

                trayTrayItem = new System.Windows.Forms.ToolStripMenuItem("关闭时最小化到托盘");
                trayTrayItem.CheckOnClick = true;
                trayTrayItem.Checked = trayEnabled;
                trayTrayItem.CheckedChanged += delegate
                {
                    trayEnabled = trayTrayItem.Checked;
                    SaveConfig();
                };

                trayAssocItem = new System.Windows.Forms.ToolStripMenuItem("注册为默认播放器（当前用户）");
                trayAssocItem.Click += delegate
                {
                    // 已注册就取消，没注册就注册：菜单文字本身就是当前状态
                    if (IsAssocRegistered()) UnregisterAssoc();
                    else RegisterAssoc();
                };

                trayWatchItem = new System.Windows.Forms.ToolStripMenuItem("监视文件夹变化");
                trayWatchItem.CheckOnClick = true;
                trayWatchItem.Checked = watchEnabled;
                trayWatchItem.CheckedChanged += delegate
                {
                    if (syncingTray) return;
                    watchEnabled = trayWatchItem.Checked;
                    RebuildWatchers();
                    SaveConfig();
                    ShowInfo(watchEnabled ? "文件夹监视：开" : "文件夹监视：关");
                };

                trayDeskItem = new System.Windows.Forms.ToolStripMenuItem("桌面歌词");
                trayDeskItem.CheckOnClick = true;
                trayDeskItem.Checked = deskLyricOn;
                trayDeskItem.CheckedChanged += delegate { SetDeskLyric(trayDeskItem.Checked); };

                trayAutoRunItem = new System.Windows.Forms.ToolStripMenuItem("开机自启（搬家后要重勾）");
                trayAutoRunItem.CheckOnClick = true;
                syncingTray = true;
                try { trayAutoRunItem.Checked = IsAutoRunOn(); }
                finally { syncingTray = false; }
                trayAutoRunItem.CheckedChanged += delegate { SetAutoRun(trayAutoRunItem.Checked); };

                System.Windows.Forms.ToolStripMenuItem quitItem =
                    new System.Windows.Forms.ToolStripMenuItem("退出");
                quitItem.Click += delegate { QuitApp(); };

                trayMenu.Items.Add(showItem);
                trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                trayMenu.Items.Add(trayPlayItem);
                trayMenu.Items.Add(prevItem);
                trayMenu.Items.Add(nextItem);
                trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                trayMenu.Items.Add(trayTrayItem);
                trayMenu.Items.Add(trayWatchItem);
                trayMenu.Items.Add(trayDeskItem);
                trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                trayMenu.Items.Add(trayAssocItem);
                trayMenu.Items.Add(trayAutoRunItem);
                trayMenu.Items.Add(quitItem);

                tray = new System.Windows.Forms.NotifyIcon();
                tray.Icon = ico;
                tray.Text = "WhalePlayer";          // 别塞歌名：超 63 字符有的系统会抛
                tray.ContextMenuStrip = trayMenu;
                tray.DoubleClick += delegate { ShowMainWindow(); };
                tray.Visible = true;
                SyncTrayMenu();
            }
            catch
            {
                tray = null;                        // 托盘建不起来也不能挡着听歌
            }
        }

        private void SyncTrayMenu()
        {
            if (trayPlayItem != null) trayPlayItem.Text = playing ? "暂停" : "播放";
            syncingTray = true;                 // 程序回写勾选别引发 CheckedChanged 去改状态
            try
            {
                if (trayTrayItem != null) trayTrayItem.Checked = trayEnabled;
                if (trayWatchItem != null) trayWatchItem.Checked = watchEnabled;
                if (trayDeskItem != null) trayDeskItem.Checked = deskLyricOn;
                if (trayAutoRunItem != null) trayAutoRunItem.Checked = autoRunOn;
            }
            finally { syncingTray = false; }
            RefreshAssocItem();
        }

        private void ShowMainWindow()
        {
            try
            {
                Show();
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();                         // WPF 里 Show 之后还得 Activate 才真到前台
            }
            catch
            {
            }
        }

        private void QuitApp()
        {
            quitting = true;
            EndSession();                           // 托盘「退出」不经过 Closing，这里自己结算
            try { SaveConfig(); }
            catch { }
            HideDeskLyric();
            DisposeTray();                          // 先把图标收掉，再关应用
            try { player.Close(); }
            catch { }
            try { System.Windows.Application.Current.Shutdown(); }
            catch { }
        }

        private void DisposeTray()
        {
            try
            {
                if (tray != null)
                {
                    tray.Visible = false;
                    tray.Dispose();
                }
            }
            catch
            {
            }
            tray = null;
            try
            {
                if (trayMenu != null) trayMenu.Dispose();
            }
            catch
            {
            }
            trayMenu = null;
            trayPlayItem = null;
            trayTrayItem = null;
            trayAssocItem = null;
            trayWatchItem = null;
            trayDeskItem = null;
            trayAutoRunItem = null;
            if (trayIcon != null && trayIconOwned)
            {
                try { trayIcon.Dispose(); }
                catch { }
            }
            trayIcon = null;
            trayIconOwned = false;
        }

        // ============================ 文件关联（手动，不点就不写注册表） ============================
        private const string ProgId = "WhalePlayer.Audio";
        private static readonly string[] AssocExts = { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".wma" };

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

        private static string AssocCommandKey
        {
            get { return "Software\\Classes\\" + ProgId + "\\shell\\open\\command"; }
        }

        // 已注册 = 有 command 键，且指向当前这个 exe（换了目录的旧注册不算）
        private static bool IsAssocRegistered()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(AssocCommandKey))
                {
                    if (k == null) return false;
                    string v = k.GetValue(null) as string;
                    if (string.IsNullOrEmpty(v)) return false;
                    return v.IndexOf(ExePath, StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch
            {
                return false;
            }
        }

        private void RegisterAssoc()
        {
            try
            {
                string exe = ExePath;
                using (Microsoft.Win32.RegistryKey k =
                    Microsoft.Win32.Registry.CurrentUser.CreateSubKey("Software\\Classes\\" + ProgId))
                {
                    k.SetValue(null, "WhalePlayer 音频");
                }
                using (Microsoft.Win32.RegistryKey k =
                    Microsoft.Win32.Registry.CurrentUser.CreateSubKey("Software\\Classes\\" + ProgId + "\\DefaultIcon"))
                {
                    k.SetValue(null, "\"" + exe + "\",0");
                }
                using (Microsoft.Win32.RegistryKey k =
                    Microsoft.Win32.Registry.CurrentUser.CreateSubKey(AssocCommandKey))
                {
                    // 路径带引号，装在带空格的目录里也能开
                    k.SetValue(null, "\"" + exe + "\" \"%1\"");
                }
                for (int i = 0; i < AssocExts.Length; i++)
                {
                    using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                        "Software\\Classes\\" + AssocExts[i] + "\\OpenWithProgids"))
                    {
                        // REG_NONE + 空数据：只往「打开方式」里加一条
                        // 不去改 .mp3 的默认值硬抢——Win10 之后抢不到，还会让「打开方式」出现重复项
                        k.SetValue(ProgId, new byte[0], Microsoft.Win32.RegistryValueKind.None);
                    }
                }
                SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);   // SHCNE_ASSOCCHANGED
                ShowInfo("已注册：右键音频文件 →「打开方式」里能看到 WhalePlayer");
            }
            catch (Exception ex)
            {
                ShowError("注册失败：" + ex.Message);
            }
            RefreshAssocItem();
        }

        private void UnregisterAssoc()
        {
            try
            {
                Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree("Software\\Classes\\" + ProgId, false);
            }
            catch
            {
            }
            for (int i = 0; i < AssocExts.Length; i++)
            {
                try
                {
                    using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                        "Software\\Classes\\" + AssocExts[i] + "\\OpenWithProgids", true))
                    {
                        if (k != null) k.DeleteValue(ProgId, false);
                    }
                }
                catch
                {
                }
            }
            try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); }
            catch { }
            ShowInfo("已取消注册");
            RefreshAssocItem();
        }

        private void RefreshAssocItem()
        {
            if (trayAssocItem == null) return;
            trayAssocItem.Text = IsAssocRegistered()
                ? "取消注册（当前用户）"
                : "注册为默认播放器（当前用户）";
        }

        // WPF 的画刷转 WinForms 的 GDI 颜色，菜单配色直接吃 P 里的色值，不另造
        private static System.Drawing.Color D(SolidColorBrush b)
        {
            System.Windows.Media.Color c = b.Color;
            return System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B);
        }

        private sealed class DarkMenuColors : System.Windows.Forms.ProfessionalColorTable
        {
            public override System.Drawing.Color MenuBorder { get { return D(P.Border); } }
            public override System.Drawing.Color MenuItemBorder { get { return D(P.Border); } }
            public override System.Drawing.Color MenuItemSelected { get { return D(P.Press); } }
            public override System.Drawing.Color MenuItemSelectedGradientBegin { get { return D(P.Press); } }
            public override System.Drawing.Color MenuItemSelectedGradientEnd { get { return D(P.Press); } }
            public override System.Drawing.Color MenuItemPressedGradientBegin { get { return D(P.Hover); } }
            public override System.Drawing.Color MenuItemPressedGradientEnd { get { return D(P.Hover); } }
            public override System.Drawing.Color ToolStripDropDownBackground { get { return D(P.Bar); } }
            public override System.Drawing.Color ImageMarginGradientBegin { get { return D(P.Bar); } }
            public override System.Drawing.Color ImageMarginGradientMiddle { get { return D(P.Bar); } }
            public override System.Drawing.Color ImageMarginGradientEnd { get { return D(P.Bar); } }
            public override System.Drawing.Color SeparatorDark { get { return D(P.Border); } }
            public override System.Drawing.Color SeparatorLight { get { return D(P.Border); } }
            public override System.Drawing.Color CheckBackground { get { return D(P.Bar); } }
            public override System.Drawing.Color CheckSelectedBackground { get { return D(P.Press); } }
            public override System.Drawing.Color CheckPressedBackground { get { return D(P.Press); } }
        }

        private sealed class DarkMenuRenderer : System.Windows.Forms.ToolStripProfessionalRenderer
        {
            public DarkMenuRenderer() : base(new DarkMenuColors())
            {
                RoundedEdges = false;
            }

            protected override void OnRenderItemCheck(System.Windows.Forms.ToolStripItemImageRenderEventArgs e)
            {
                // 系统自带的对勾是深色，压在深底上看不见，这里自己画一个
                System.Drawing.Rectangle r = e.ImageRectangle;
                if (r.Width <= 0 || r.Height <= 0)
                    r = new System.Drawing.Rectangle(4, 0, 16, e.Item.Height);
                using (System.Drawing.StringFormat sf = new System.Drawing.StringFormat())
                using (System.Drawing.SolidBrush br = new System.Drawing.SolidBrush(D(P.Text)))
                using (System.Drawing.Font f = new System.Drawing.Font("Segoe UI Symbol", 9f))
                {
                    sf.Alignment = System.Drawing.StringAlignment.Center;
                    sf.LineAlignment = System.Drawing.StringAlignment.Center;
                    e.Graphics.DrawString("✓", f, br,
                        new System.Drawing.RectangleF(r.X, r.Y, r.Width, r.Height), sf);
                }
            }
        }

        // ============================ 歌词 ============================
        private void ShowNoLyric()
        {
            lyrics = null;
            lyricRaw = null;
            curLyricIdx = -1;
            lyricBlocks.Clear();
            if (lyricsStack == null) return;
            lyricsStack.Children.Clear();
            TextBlock nb = new TextBlock();
            nb.Text = "没有歌词";
            nb.Foreground = P.Sub;
            nb.FontSize = 13;
            nb.Margin = new Thickness(0, 6, 0, 0);
            lyricsStack.Children.Add(nb);
        }

        private void LoadLyrics(Track t)
        {
            // 先同名 .lrc，再退到音频内嵌，再退到 exe 旁边的缓存；几样都没有才算没歌词
            string text = (t == null) ? null : LyricParser.ReadLrcFile(t.FilePath);
            bool embedded = false;
            if (string.IsNullOrEmpty(text) && t != null)
            {
                text = LyricParser.ReadEmbedded(t.FilePath);
                embedded = !string.IsNullOrEmpty(text);
            }
            if (string.IsNullOrEmpty(text) && t != null) text = ReadLyricCache(t.FilePath);
            if (string.IsNullOrEmpty(text)) { ShowNoLyric(); return; }

            List<Lyric> parsed = LyricParser.Parse(text);
            if ((parsed == null || parsed.Count == 0) && embedded)
            {
                // 内嵌的是纯文本：按行数均分时长造伪时间轴，照样能滚
                string pseudo = (t.HasLength && t.Length > TimeSpan.Zero) ? LyricParser.BuildLrc(text, t.Length) : null;
                if (pseudo != null) parsed = LyricParser.Parse(pseudo);
            }
            if (parsed == null || parsed.Count == 0) { ShowNoLyric(); return; }

            lyrics = parsed;
            lyricRaw = text;
            curLyricIdx = -1;
            lyricBlocks.Clear();
            lyricsStack.Children.Clear();
            for (int i = 0; i < lyrics.Count; i++)
            {
                string raw = lyrics[i].Text;
                if (raw == null) raw = "";
                string simp = T2S.Convert(raw);      // 填面板时转一次，滚动时不再转

                // 一行歌词一个竖向容器：原文在上、简体在下；容器高度固定，滚动定位才准
                StackPanel row = new StackPanel();
                row.Height = LyricLineHeight;
                row.VerticalAlignment = VerticalAlignment.Top;
                // 透明背景不设就没有命中区域，WPF 不会给空背景的容器发鼠标事件
                row.Background = Brushes.Transparent;
                row.Cursor = Cursors.Hand;
                row.ToolTip = "点击跳到这句";
                int idx = i;                                  // 闭包要拷一份，别直接捕 i
                row.MouseLeftButtonUp += delegate { SeekLyric(idx); };

                TextBlock main = new TextBlock();
                main.Text = raw;
                main.Foreground = P.Sub;
                main.FontSize = 13;
                // 两行时整体略靠上留出第二行；只有一行时在 42 的格子里居中，看起来才不空
                main.Margin = new Thickness(0, (simp != raw) ? 5 : 12, 0, 0);
                main.TextTrimming = TextTrimming.CharacterEllipsis;
                main.VerticalAlignment = VerticalAlignment.Top;
                row.Children.Add(main);

                if (simp != raw)
                {
                    TextBlock sub = new TextBlock();
                    sub.Text = simp;
                    sub.Foreground = P.Sub;          // 第二行始终次要色，高亮也不换
                    sub.FontSize = 11;
                    sub.TextTrimming = TextTrimming.CharacterEllipsis;
                    sub.VerticalAlignment = VerticalAlignment.Top;
                    row.Children.Add(sub);
                }

                lyricsStack.Children.Add(row);
                lyricBlocks.Add(main);               // 高亮只动第一行，别把容器塞进来
            }
        }

        // 点歌词某一行：播放跳到那句，进度条跟着走，立刻高亮
        private void SeekLyric(int idx)
        {
            if (lyrics == null || idx < 0 || idx >= lyrics.Count) return;
            if (current == null) return;                     // 没歌的时候别动
            double sec = lyrics[idx].Time.TotalSeconds;
            try
            {
                player.Position = lyrics[idx].Time;
            }
            catch
            {
                return;                                      // 引擎还没打开媒体，跳不了就别硬跳
            }
            if (progSlider != null) progSlider.Value = sec;
            if (curTime != null) curTime.Text = Track.Fmt(lyrics[idx].Time);
            curLyricIdx = -1;                                // UpdateLyrics 开头 idx==curLyricIdx 会 return，先打掉
            UpdateLyrics(sec);
        }

        private int FindLyricIndex(double pos)
        {
            if (lyrics == null || lyrics.Count == 0) return -1;
            int lo = 0, hi = lyrics.Count - 1, ans = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (lyrics[mid].Time.TotalSeconds <= pos) { ans = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            return ans;
        }

        private void ScrollLyricToCenter(int idx)
        {
            if (idx < 0 || lyricsScroll == null) return;
            double top = idx * LyricLineHeight;
            double vp = lyricsScroll.ViewportHeight;
            double target = top + LyricLineHeight / 2.0 - vp / 2.0;
            if (target < 0) target = 0;
            lyricsScroll.ScrollToVerticalOffset(target);
        }

        private void UpdateLyrics(double posSeconds)
        {
            if (lyrics == null || lyrics.Count == 0) return;
            int idx = FindLyricIndex(posSeconds);
            if (idx == curLyricIdx) return;
            curLyricIdx = idx;
            for (int i = 0; i < lyricBlocks.Count; i++)
                lyricBlocks[i].Foreground = (i == idx) ? P.Text : P.Sub;
            ScrollLyricToCenter(idx);
        }

        // ============================ 封面 ============================
        // 内嵌 → 同目录同名图 / cover.jpg / folder.jpg → 占位；三样都空才去网上搜
        private void LoadCover(Track t)
        {
            coverBytes = null;
            if (t != null)
            {
                coverBytes = Tagger.ReadCover(t.FilePath);
                if (coverBytes == null || coverBytes.Length == 0)
                    coverBytes = ReadSidecarCover(t.FilePath);
            }
            if (coverBytes == null || coverBytes.Length == 0)
            {
                ShowCoverPlaceholder();
                if (t != null && autoCover) StartAutoCover(t);
                return;
            }
            ShowCoverBytes(coverBytes);
        }

        // 同目录同名图片 → cover.jpg → folder.jpg，找不到返回 null
        private static byte[] ReadSidecarCover(string audioPath)
        {
            if (string.IsNullOrEmpty(audioPath)) return null;
            string dir = Path.GetDirectoryName(audioPath);
            if (string.IsNullOrEmpty(dir)) return null;
            string bare = Path.GetFileNameWithoutExtension(audioPath);
            string sub = Path.Combine(dir, "covers");      // 封面也可以收进 covers\ 子目录，跟歌词的 LRC\ 一个路子
            string[] tries = new string[]
            {
                Path.Combine(dir, bare + ".jpg"),
                Path.Combine(dir, bare + ".png"),
                Path.Combine(sub, bare + ".jpg"),
                Path.Combine(sub, bare + ".png"),
                Path.Combine(dir, "cover.jpg"),
                Path.Combine(dir, "folder.jpg"),
                Path.Combine(sub, "cover.jpg"),
                Path.Combine(sub, "folder.jpg"),
            };
            for (int i = 0; i < tries.Length; i++)
            {
                try { if (File.Exists(tries[i])) return File.ReadAllBytes(tries[i]); }
                catch { }
            }
            return ReadCoverCache(audioPath);     // 网上搜来的封面缓存在 exe 旁边，不再往歌旁边扔 jpg
        }

        // 有了字节就显示（内嵌 / sidecar / 网上搜来的都走这里，省得回头再判断一次）
        private void ShowCoverBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) { ShowCoverPlaceholder(); return; }
            coverBytes = bytes;
            if (coverImg == null || coverPlaceholder == null) return;
            try
            {
                using (MemoryStream ms = new MemoryStream(bytes))
                {
                    BitmapImage bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.DecodePixelWidth = 256;
                    bi.StreamSource = ms;
                    bi.EndInit();
                    bi.Freeze();
                    coverImg.Source = bi;
                    coverImg.Visibility = Visibility.Visible;
                    coverPlaceholder.Visibility = Visibility.Collapsed;
                }
            }
            catch
            {
                ShowCoverPlaceholder();
            }
        }

        private void StartAutoCover(Track t)
        {
            if (coverSearching || coverBatchRunning || t == null) return;   // 批量在跑就别开第二条线程抢同一个 jpg
            coverSearching = true;
            string path = t.FilePath;
            string title = t.Title;
            string artist = t.Artist;
            TimeSpan len = t.Length;
            bool has = t.HasLength;
            Thread th = new Thread(delegate()
            {
                byte[] bytes = null;
                try
                {
                    string url;
                    if (LrcSearch.FindCover(title, artist, len, has, out url))
                        bytes = LrcSearch.GetBytes(url);
                    if (bytes != null && bytes.Length > 1024)
                    {
                        // 存进 exe 旁边的 cache\cover\，音乐文件夹保持干净
                        try
                        {
                            string cj = MediaCachePath("cover", path, ".jpg");
                            if (cj != null && !File.Exists(cj)) File.WriteAllBytes(cj, bytes);
                        }
                        catch { }                    // 缓存写不进去也照样显示这次的图
                    }
                    else bytes = null;
                }
                catch { bytes = null; }
                string got = path;
                byte[] ok = bytes;
                Dispatcher.BeginInvoke(new Action(delegate()
                {
                    coverSearching = false;
                    bool same = current != null && string.Equals(current.FilePath, got, StringComparison.OrdinalIgnoreCase);
                    if (ok != null && same) { ShowCoverBytes(ok); return; }   // 直接显示，别再走 LoadCover 免得又触发搜索
                    if (!same && current != null && autoCover && (coverBytes == null || coverBytes.Length == 0))
                        StartAutoCover(current);                             // 搜的时候已经切歌了，给新的这首补一次
                }));
            });
            th.IsBackground = true;
            th.Start();
        }

        private void ShowCoverPlaceholder()
        {
            coverBytes = null;
            if (coverImg != null) { coverImg.Source = null; coverImg.Visibility = Visibility.Collapsed; }
            if (coverPlaceholder != null) coverPlaceholder.Visibility = Visibility.Visible;
        }

        private void OpenCoverWindow()
        {
            if (coverBytes == null || coverBytes.Length == 0) return;
            try
            {
                BitmapImage bi;
                using (MemoryStream ms = new MemoryStream(coverBytes))
                {
                    bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = ms;
                    bi.EndInit();
                    bi.Freeze();
                }
                double maxW = SystemParameters.WorkArea.Width - 40;
                double maxH = SystemParameters.WorkArea.Height - 40;
                double w = Math.Min(bi.PixelWidth, maxW);
                double h = Math.Min(bi.PixelHeight, maxH);
                if (w < 200) w = 200;
                if (h < 150) h = 150;

                Window wnd = new Window();
                wnd.Title = current != null ? "封面 · " + current.Title : "封面";
                wnd.Width = w;
                wnd.Height = h;
                wnd.Background = P.Bg;
                wnd.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                wnd.Owner = this;
                Image img = new Image();
                img.Source = bi;
                img.Stretch = Stretch.Uniform;
                wnd.Content = img;
                wnd.Show();
            }
            catch (Exception ex)
            {
                ShowError("打开封面失败：" + ex.Message);
            }
        }

        // ============================ 歌曲信息 ============================
        private void ShowTrackInfo()
        {
            Track t = list != null ? list.SelectedItem as Track : null;
            if (t == null) return;
            int n = list.SelectedItems.Count;

            long size = 0;
            try { size = new FileInfo(t.FilePath).Length; }
            catch { }
            string kbps = "--";
            if (t.HasLength && size > 0 && t.Length.TotalSeconds > 0)
                kbps = ((int)Math.Round(size * 8.0 / t.Length.TotalSeconds / 1000.0)).ToString(CultureInfo.InvariantCulture) + " kbps";
            string srText = t.SampleRate > 0 ? t.SampleRate.ToString(CultureInfo.InvariantCulture) + " Hz" : "--";
            string ext = Path.GetExtension(t.FilePath);
            ext = string.IsNullOrEmpty(ext) ? "--" : ext.ToUpperInvariant();
            string sizeText = size > 0
                ? (size / 1024.0 / 1024.0).ToString("0.00", CultureInfo.InvariantCulture) + " MB"
                : "--";

            Window wnd = new Window();
            wnd.Title = n > 1 ? "歌曲信息（共 " + n + " 首）" : "歌曲信息";
            wnd.Background = P.Bg;
            wnd.Foreground = P.Text;
            wnd.FontFamily = FontFamily;
            wnd.FontSize = 13;
            wnd.SizeToContent = SizeToContent.WidthAndHeight;
            wnd.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            wnd.Owner = this;
            wnd.ResizeMode = ResizeMode.NoResize;

            StackPanel sp = new StackPanel();
            sp.Margin = new Thickness(18, 16, 18, 16);

            sp.Children.Add(InfoRow("标题", string.IsNullOrEmpty(t.Title) ? "--" : t.Title));
            sp.Children.Add(InfoRow("歌手", string.IsNullOrEmpty(t.Artist) ? "--" : t.Artist));
            sp.Children.Add(InfoRow("专辑", string.IsNullOrEmpty(t.Album) ? "--" : t.Album));
            sp.Children.Add(InfoRow("时长", t.HasLength ? Track.Fmt(t.Length) : "--:--"));
            sp.Children.Add(InfoRow("格式", ext));
            sp.Children.Add(InfoRow("文件大小", sizeText));
            sp.Children.Add(InfoRow("平均码率", kbps));
            sp.Children.Add(InfoRow("采样率", srText));

            TextBlock cap = new TextBlock();
            cap.Text = "完整路径";
            cap.Foreground = P.Sub;
            cap.Margin = new Thickness(0, 8, 0, 4);
            sp.Children.Add(cap);

            TextBox pathBox = new TextBox();
            pathBox.Text = t.FilePath;
            pathBox.IsReadOnly = true;
            pathBox.Background = P.Ctrl;
            pathBox.Foreground = P.Text;
            pathBox.BorderBrush = P.Border;
            pathBox.BorderThickness = new Thickness(1);
            pathBox.Padding = new Thickness(6, 4, 6, 4);
            pathBox.Width = 460;
            pathBox.TextWrapping = TextWrapping.Wrap;
            pathBox.MaxHeight = 120;
            pathBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            sp.Children.Add(pathBox);

            wnd.Content = sp;
            wnd.Show();
        }

        private StackPanel InfoRow(string label, string value)
        {
            StackPanel row = new StackPanel();
            row.Orientation = Orientation.Horizontal;
            row.Margin = new Thickness(0, 3, 0, 3);
            TextBlock cap = new TextBlock();
            cap.Text = label;
            cap.Foreground = P.Sub;
            cap.Width = 68;
            cap.VerticalAlignment = VerticalAlignment.Top;
            TextBlock val = new TextBlock();
            val.Text = string.IsNullOrEmpty(value) ? "--" : value;
            val.Foreground = P.Text;
            val.TextWrapping = TextWrapping.Wrap;
            val.MaxWidth = 400;
            row.Children.Add(cap);
            row.Children.Add(val);
            return row;
        }

        // ============================ 重复歌检测 ============================
        // 判定：标题 + 歌手归一化（NKey：繁转简 + 去标点空白）后相同的算一组
        private void ShowDuplicates()
        {
            List<List<Track>> groups = FindDuplicateGroups();
            if (groups.Count == 0) { ShowInfo("没有发现重复歌曲"); return; }

            Window wnd = new Window();
            wnd.Title = "查找重复歌曲";
            wnd.Background = P.Bg;
            wnd.Foreground = P.Text;
            wnd.FontFamily = FontFamily;
            wnd.FontSize = 13;
            wnd.Width = 880;
            wnd.Height = 620;
            wnd.MinWidth = 660;
            wnd.MinHeight = 400;
            wnd.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            wnd.Owner = this;

            Grid g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock head = new TextBlock();
            head.Text = "共 " + groups.Count + " 组重复，每组默认选码率最高的那首";
            head.Foreground = P.Sub;
            head.Margin = new Thickness(16, 12, 16, 6);
            Grid.SetRow(head, 0);
            g.Children.Add(head);

            StackPanel body = new StackPanel();
            body.Margin = new Thickness(16, 0, 16, 10);

            List<RadioButton[]> picks = new List<RadioButton[]>();
            for (int gi = 0; gi < groups.Count; gi++)
            {
                List<Track> grp = groups[gi];
                TextBlock gt = new TextBlock();
                gt.Text = GroupTitle(grp);
                gt.Foreground = P.Text;
                gt.Margin = new Thickness(0, 12, 0, 4);
                body.Children.Add(gt);

                RadioButton[] row = new RadioButton[grp.Count];
                int best = BestBitrateIndex(grp);
                string gname = "dupg" + gi.ToString(CultureInfo.InvariantCulture);
                for (int i = 0; i < grp.Count; i++)
                {
                    Track t = grp[i];
                    RadioButton rb = new RadioButton();
                    rb.GroupName = gname;
                    rb.Foreground = P.Text;
                    rb.Margin = new Thickness(16, 2, 0, 2);
                    rb.IsChecked = (i == best);
                    rb.Content = DupRowText(t);
                    rb.ToolTip = t.FilePath;
                    rb.Tag = t.FilePath;                 // 删除时按这个找文件
                    row[i] = rb;
                    body.Children.Add(rb);
                }
                picks.Add(row);
            }

            ScrollViewer sv = new ScrollViewer();
            sv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            sv.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            sv.Background = P.Bg;
            sv.Content = body;
            Grid.SetRow(sv, 1);
            g.Children.Add(sv);

            DockPanel foot = new DockPanel();
            foot.LastChildFill = true;
            foot.Margin = new Thickness(16, 8, 16, 14);
            Grid.SetRow(foot, 2);
            g.Children.Add(foot);

            Button del = MakeButton("保留选中的，其余移出列表", 230, 32);
            DockPanel.SetDock(del, Dock.Right);
            foot.Children.Add(del);

            TextBlock note = new TextBlock();
            note.Text = "只从列表里摘掉，磁盘上的文件一个都不删";
            note.Foreground = P.Sub;
            note.FontSize = 12;
            note.VerticalAlignment = VerticalAlignment.Center;
            foot.Children.Add(note);

            Window wref = wnd;
            List<RadioButton[]> pref = picks;
            del.Click += delegate { RemoveDupExtras(wref, pref); };

            wnd.Content = g;
            wnd.Show();
        }

        private List<List<Track>> FindDuplicateGroups()
        {
            Dictionary<string, List<Track>> map = new Dictionary<string, List<Track>>(StringComparer.OrdinalIgnoreCase);
            List<string> order = new List<string>();
            for (int i = 0; i < all.Count; i++)
            {
                Track t = all[i];
                if (t == null || string.IsNullOrEmpty(t.FilePath)) continue;
                string key = LrcSearch.NKey(t.Title) + "|" + LrcSearch.NKey(t.Artist);
                if (key == "|") continue;                   // 标题歌手都空，没法判重
                List<Track> b;
                if (!map.TryGetValue(key, out b))
                {
                    b = new List<Track>();
                    map[key] = b;
                    order.Add(key);
                }
                b.Add(t);
            }
            List<List<Track>> res = new List<List<Track>>();
            for (int i = 0; i < order.Count; i++)
                if (map[order[i]].Count > 1) res.Add(map[order[i]]);
            return res;
        }

        // 码率 = 文件大小 × 8 ÷ 时长；算不出来当 0（这种自然排在后面）
        private static double BitrateOf(Track t)
        {
            try
            {
                long size = new FileInfo(t.FilePath).Length;
                if (t.HasLength && t.Length.TotalSeconds > 0)
                    return size * 8.0 / t.Length.TotalSeconds / 1000.0;
            }
            catch { }
            return 0;
        }

        private static int BestBitrateIndex(List<Track> grp)
        {
            int best = 0;
            double bv = -1;
            for (int i = 0; i < grp.Count; i++)
            {
                double v = BitrateOf(grp[i]);
                if (v > bv) { bv = v; best = i; }
            }
            return best;
        }

        private static string GroupTitle(List<Track> grp)
        {
            Track t = grp[0];
            string title = string.IsNullOrEmpty(t.Title) ? Path.GetFileName(t.FilePath) : t.Title;
            string artist = string.IsNullOrEmpty(t.Artist) ? "未知歌手" : t.Artist;
            return title + " - " + artist + " · " + grp.Count + " 个";
        }

        private static string DupRowText(Track t)
        {
            string ext = Path.GetExtension(t.FilePath);
            ext = string.IsNullOrEmpty(ext) ? "--" : ext.TrimStart('.').ToUpperInvariant();
            long size = 0;
            try { size = new FileInfo(t.FilePath).Length; }
            catch { }
            double kb = BitrateOf(t);
            string sizeText = size > 0 ? (size / 1024.0 / 1024.0).ToString("0.00", CultureInfo.InvariantCulture) + " MB" : "--";
            string br = kb > 0 ? ((int)Math.Round(kb)).ToString(CultureInfo.InvariantCulture) + " kbps" : "--";
            return ext + " · " + br + " · " + sizeText + " · " + t.FilePath;
        }

        // 这一版不删磁盘：Microsoft.VisualBasic 没被引用（build.cmd 里没有 /r），
        // shell32 的 SHFileOperation 在这台机器上试过两版都直接把文件删了、不进回收站，
        // 所以按任务书的兜底走「只移除出列表」，一个字节都不碰
        private void RemoveDupExtras(Window wnd, List<RadioButton[]> groups)
        {
            List<string> kill = new List<string>();
            for (int gi = 0; gi < groups.Count; gi++)
            {
                RadioButton[] row = groups[gi];
                string keep = null;
                for (int i = 0; i < row.Length; i++)
                {
                    if (row[i].IsChecked == true) keep = row[i].Tag as string;
                }
                for (int i = 0; i < row.Length; i++)
                {
                    string p = row[i].Tag as string;
                    if (string.IsNullOrEmpty(p)) continue;
                    if (keep != null && string.Equals(p, keep, StringComparison.OrdinalIgnoreCase)) continue;
                    kill.Add(p);
                }
            }
            if (kill.Count == 0) { ShowInfo("没有要移除的文件"); return; }

            MessageBoxResult r = MessageBox.Show(
                "共 " + kill.Count + " 个文件会从列表里移除。\n磁盘上的文件不动，之后想删自己去资源管理器删。继续？",
                "查找重复歌曲", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (r != MessageBoxResult.OK) return;

            for (int i = 0; i < kill.Count; i++) RemovePathFromLibrary(kill[i]);
            SaveConfig();
            try { wnd.Close(); }
            catch { }
            RebuildView();
            BuildWall();
            UpdateLibText();
            ShowInfo("已从列表移除 " + kill.Count + " 首重复歌（磁盘没动）");
        }

        // 从库里摘掉一个路径（删文件之后用）：收藏、最近、当前播放一起清
        private void RemovePathFromLibrary(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (current != null && string.Equals(current.FilePath, path, StringComparison.OrdinalIgnoreCase)) StopAndClear();
            for (int i = all.Count - 1; i >= 0; i--)
            {
                if (!string.Equals(all[i].FilePath, path, StringComparison.OrdinalIgnoreCase)) continue;
                Track t = all[i];
                seen.Remove(t.FilePath);
                view.Remove(t);
                all.RemoveAt(i);
            }
            favSet.Remove(path);
            for (int i = recent.Count - 1; i >= 0; i--)
            {
                if (string.Equals(recent[i].Path, path, StringComparison.OrdinalIgnoreCase)) recent.RemoveAt(i);
            }
        }

        // ============================ 快捷键说明 ============================
        private void ShowShortcuts()
        {
            Window wnd = new Window();
            wnd.Title = "快捷键";
            wnd.Background = P.Bg;
            wnd.Foreground = P.Text;
            wnd.FontFamily = FontFamily;
            wnd.FontSize = 13;
            wnd.SizeToContent = SizeToContent.WidthAndHeight;
            wnd.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            wnd.Owner = this;
            wnd.ResizeMode = ResizeMode.NoResize;

            // 逐条对着 OnKeyDown / list.PreviewKeyDown / OnListDoubleClick 写的，没实现的别往上加
            string[] keys = { "空格", "← →", "↑ ↓", "Ctrl + A", "Esc", "双击", "媒体键", "Ctrl+Alt+空格", "Ctrl+Alt+← →", "F1" };
            string[] desc = { "播放 / 暂停", "后退 / 前进 5 秒", "音量 +5 / -5", "全选", "清空搜索框", "播放选中的歌",
                              "播放暂停 / 上一首 / 下一首（程序在跑就管用）", "播放 / 暂停（全局）", "上一首 / 下一首（全局）", "这个窗口" };

            StackPanel sp = new StackPanel();
            sp.Margin = new Thickness(22, 18, 22, 18);

            for (int i = 0; i < keys.Length; i++)
            {
                StackPanel row = new StackPanel();
                row.Orientation = Orientation.Horizontal;
                row.Margin = new Thickness(0, 4, 0, 4);
                TextBlock k = new TextBlock();
                k.Text = keys[i];
                k.Foreground = P.Text;
                k.Width = 90;
                TextBlock d = new TextBlock();
                d.Text = desc[i];
                d.Foreground = P.Sub;
                d.Margin = new Thickness(18, 0, 0, 0);
                row.Children.Add(k);
                row.Children.Add(d);
                sp.Children.Add(row);
            }

            TextBlock note = new TextBlock();
            note.Text = "全局那几条能在「设置 → 全局快捷键」里关掉";
            note.Foreground = P.Sub;
            note.FontSize = 12;
            note.Margin = new Thickness(0, 12, 0, 0);
            sp.Children.Add(note);

            wnd.Content = sp;
            wnd.Show();
        }

        // ============================ 设置 ============================
        // 照 ShowShortcuts 的写法：独立窗口、深色底、两列（左边说法、右边勾选）
        private void ShowSettings()
        {
            Window wnd = new Window();
            wnd.Title = "设置";
            wnd.Width = 460;
            wnd.Height = 400;
            wnd.Background = P.Bg;
            wnd.Foreground = P.Text;
            wnd.FontFamily = FontFamily;
            wnd.FontSize = 13;
            wnd.Owner = this;
            wnd.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            wnd.ResizeMode = ResizeMode.NoResize;

            Grid g = new Grid();
            g.Margin = new Thickness(22, 20, 22, 16);
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int i = 0; i < 9; i++)
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            wnd.Content = g;

            // 1 托盘
            CheckBox cbTray = MakeSettingCheck(g, 0, "关闭时最小化到托盘", trayEnabled);
            cbTray.Click += delegate
            {
                trayEnabled = (cbTray.IsChecked == true);
                SaveConfig();
                SyncTrayMenu();                     // 托盘菜单那颗跟着勾
                ShowInfo(trayEnabled ? "关闭时最小化到托盘：开" : "关闭时最小化到托盘：关");
            };

            // 2 自动搜封面
            CheckBox cbCover = MakeSettingCheck(g, 1, "自动搜索封面", autoCover);
            cbCover.Click += delegate
            {
                autoCover = (cbCover.IsChecked == true);
                if (miAutoCoverField != null) miAutoCoverField.IsChecked = autoCover;   // 右键菜单那颗同步
                SaveConfig();
                ShowInfo(autoCover ? "自动搜索封面：开" : "自动搜索封面：关");
            };

            // 3 文件夹监视
            CheckBox cbWatch = MakeSettingCheck(g, 2, "监视文件夹变化", watchEnabled);
            cbWatch.Click += delegate
            {
                watchEnabled = (cbWatch.IsChecked == true);
                RebuildWatchers();                  // 关了就全 Dispose，开了按现有目录重建
                SaveConfig();
                SyncTrayMenu();
                ShowInfo(watchEnabled ? "文件夹监视：开" : "文件夹监视：关");
            };

            // 4 桌面歌词（SetDeskLyric 自己会存 cfg、同步托盘、报状态）
            CheckBox cbDesk = MakeSettingCheck(g, 3, "桌面歌词", deskLyricOn);
            cbDesk.Click += delegate
            {
                SetDeskLyric(cbDesk.IsChecked == true);
                cbDesk.IsChecked = deskLyricOn;     // 窗口建不起来时会回滚，勾选跟着真实状态
            };

            // 5 开机自启（注册表，不进 cfg）
            CheckBox cbRun = MakeSettingCheck(g, 4, "开机自启", IsAutoRunOn());
            cbRun.Click += delegate
            {
                SetAutoRun(cbRun.IsChecked == true);
                cbRun.IsChecked = IsAutoRunOn();    // 写注册表失败时别留个假的勾
            };

            // 6 播不了的文件自动转换（提示里写「需要 ffmpeg」，框上放全了会被 ffmpeg 那行挤断）
            CheckBox cbConvert = MakeSettingCheck(g, 5, "播不了的文件自动转换", autoConvert);
            cbConvert.ToolTip = "需要 ffmpeg，路径在下一行指定";
            cbConvert.Click += delegate
            {
                autoConvert = (cbConvert.IsChecked == true);
                SaveConfig();
                ShowInfo(autoConvert ? "自动转换：开" : "自动转换：关");
            };

            // 7 ffmpeg 路径（只读显示 + 选择…）
            TextBlock lbFf = new TextBlock();
            lbFf.Text = "ffmpeg";
            lbFf.Foreground = P.Text;
            lbFf.VerticalAlignment = VerticalAlignment.Center;
            lbFf.Margin = new Thickness(0, 0, 0, 16);
            Grid.SetRow(lbFf, 6);
            Grid.SetColumn(lbFf, 0);
            g.Children.Add(lbFf);

            TextBlock ffText = new TextBlock();
            ffText.Foreground = P.Sub;
            ffText.FontSize = 11;
            ffText.VerticalAlignment = VerticalAlignment.Center;
            ffText.Margin = new Thickness(8, 0, 8, 16);
            ffText.TextTrimming = TextTrimming.CharacterEllipsis;
            ffText.MaxWidth = 150;   // 再宽就把左边的字挤断了

            string ffNow = ResolveFfmpeg();
            ffText.Text = ffNow == null ? "没找到" : ffNow;
            ffText.ToolTip = ffNow == null ? "PATH 里没有，也不是 exe 同目录的 ffmpeg.exe" : ffNow;

            Button ffPick = MakeButton("选择…", 62, 24);
            ffPick.Margin = new Thickness(0, 0, 0, 16);
            ffPick.Click += delegate
            {
                try
                {
                    using (System.Windows.Forms.OpenFileDialog dlg = new System.Windows.Forms.OpenFileDialog())
                    {
                        dlg.Title = "选择 ffmpeg.exe";
                        dlg.Filter = "ffmpeg (ffmpeg.exe)|ffmpeg.exe|可执行文件 (*.exe)|*.exe";
                        dlg.CheckFileExists = true;
                        dlg.Multiselect = false;
                        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                        ffmpegCfg = dlg.FileName;
                        ResetFfmpegCache();
                        SaveConfig();
                        string now = ResolveFfmpeg();
                        ffText.Text = now == null ? "没找到" : now;
                        ffText.ToolTip = now;
                        ShowInfo("ffmpeg 路径已保存");
                    }
                }
                catch (Exception ex)
                {
                    ShowError("选 ffmpeg 失败：" + ex.Message);
                }
            };

            StackPanel ffRow = new StackPanel();
            ffRow.Orientation = Orientation.Horizontal;
            ffRow.HorizontalAlignment = HorizontalAlignment.Right;
            ffRow.VerticalAlignment = VerticalAlignment.Center;
            ffRow.Children.Add(ffText);
            ffRow.Children.Add(ffPick);
            Grid.SetRow(ffRow, 6);
            Grid.SetColumn(ffRow, 1);
            g.Children.Add(ffRow);

            // 8 音量归一化：勾选和「扫描音量…」挤在同一行（第 7 行原来空着）
            CheckBox cbNorm = MakeSettingCheck(g, 7, "音量归一化", normalizeOn);
            cbNorm.Click += delegate
            {
                normalizeOn = (cbNorm.IsChecked == true);
                SaveConfig();
                // 立刻按新设置重算当前这首的音量，不用等下一首
                if (current != null)
                {
                    double gg = normalizeOn ? GainFor(current.FilePath) : 0;
                    try
                    {
                        player.Volume = Math.Max(0.0, Math.Min(1.0,
                            (volSlider.Value / 100.0) * Math.Pow(10, gg / 20.0)));
                    }
                    catch { }
                }
                ShowInfo(normalizeOn ? "音量归一化：开" : "音量归一化：关");
            };

            gainScanBtn = MakeButton("扫描音量…", 96, 24);
            gainScanBtn.Margin = new Thickness(0, 0, 0, 16);
            gainScanBtn.Click += delegate { ScanGains(); };

            // MakeSettingCheck 把勾选直接放在第 7 行第 1 列，按钮也放那儿会叠住：
            // 把勾选摘下来跟按钮装进一个横排，整体仍占第 7 行第 1 列
            g.Children.Remove(cbNorm);
            cbNorm.HorizontalAlignment = HorizontalAlignment.Left;
            cbNorm.Margin = new Thickness(0, 0, 10, 0);
            StackPanel normRow = new StackPanel();
            normRow.Orientation = Orientation.Horizontal;
            normRow.HorizontalAlignment = HorizontalAlignment.Right;
            normRow.VerticalAlignment = VerticalAlignment.Center;
            normRow.Margin = new Thickness(0, 0, 0, 16);
            normRow.Children.Add(cbNorm);
            normRow.Children.Add(gainScanBtn);
            Grid.SetRow(normRow, 7);
            Grid.SetColumn(normRow, 1);
            g.Children.Add(normRow);

            // 9 全局快捷键：关掉就把六条全部注销
            CheckBox cbHot = MakeSettingCheck(g, 8, "全局快捷键", hotkeysOn);
            cbHot.ToolTip = "媒体键 + Ctrl+Alt+空格 / ← / →";
            cbHot.Click += delegate
            {
                hotkeysOn = (cbHot.IsChecked == true);
                if (hotkeysOn) RegisterHotKeys();      // 开：重新抢一遍
                else UnregisterHotKeys();              // 关：全注销，别占着系统组合键
                SaveConfig();
                ShowInfo(hotkeysOn ? HotKeySummary() : "全局快捷键：关");
            };

            TextBlock note = new TextBlock();
            note.Text = "勾选立刻生效，同时写进 whale.cfg";
            note.Foreground = P.SideSub;
            note.FontSize = 11;
            note.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetRow(note, 9);
            Grid.SetColumn(note, 0);
            Grid.SetColumnSpan(note, 2);
            g.Children.Add(note);

            Button close = MakeButton("关闭", 84, 30);
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.Click += delegate { wnd.Close(); };
            Grid.SetRow(close, 10);
            Grid.SetColumnSpan(close, 2);
            g.Children.Add(close);

            wnd.Show();
            wnd.UpdateLayout();
            // 高度受窗口限住时 DesiredSize 会被夹住，按不限高重新量一次才知道真正要多高；
            // 窗口 ActualHeight 跟不上设定值时一次补不够，循环几次到不再差
            for (int i = 0; i < 4; i++)
            {
                g.Measure(new Size(g.ActualWidth, double.PositiveInfinity));
                double needH = g.DesiredSize.Height;
                if (needH <= g.ActualHeight + 0.5) break;
                wnd.Height = Math.Ceiling(wnd.Height + (needH - g.ActualHeight));
                wnd.UpdateLayout();
            }
        }

        // 设置窗口里的一行：左边说法，右边复选框
        private CheckBox MakeSettingCheck(Grid g, int row, string text, bool on)
        {
            TextBlock lb = new TextBlock();
            lb.Text = text;
            lb.Foreground = P.Text;
            lb.VerticalAlignment = VerticalAlignment.Center;
            lb.Margin = new Thickness(0, 0, 0, 16);
            Grid.SetRow(lb, row);
            Grid.SetColumn(lb, 0);
            g.Children.Add(lb);

            CheckBox cb = new CheckBox();
            cb.IsChecked = on;
            cb.VerticalAlignment = VerticalAlignment.Center;
            cb.HorizontalAlignment = HorizontalAlignment.Right;
            cb.Margin = new Thickness(0, 0, 0, 16);
            cb.Foreground = P.Text;
            cb.Cursor = Cursors.Hand;
            Grid.SetRow(cb, row);
            Grid.SetColumn(cb, 1);
            g.Children.Add(cb);
            return cb;
        }

        // ============================ 列表 / 搜索 ============================
        // 过滤优先级：专辑钻取 / 歌手钻取（互斥）→ 我喜欢 → 最近 → 搜索词
        private void RebuildView()
        {
            if (viewKind == VkHeat) return;                  // 第二十轮：热力图不用列表，别顺手把列表又填上
            string q = search == null ? "" : search.Text.Trim();
            Track sel = (list == null) ? null : list.SelectedItem as Track;   // 排序/过滤后选中项别丢
            if (historyFilter)
            {
                RebuildHistoryView(q, sel);
                return;
            }
            List<Track> picked = new List<Track>();
            for (int i = 0; i < all.Count; i++)
            {
                Track t = all[i];
                if (albumFilter != null && (t.Album ?? "") != albumFilter) continue;    // 专辑钻取
                if (artistFilter != null && !string.Equals(ArtistKey(t.Artist), artistFilter, StringComparison.OrdinalIgnoreCase)) continue; // 歌手钻取
                if (folderFilter != null && !InFolder(t, folderFilter)) continue;        // 左栏文件夹钻取
                if (favFilter && !t.Fav) continue;                                     // 我喜欢
                if (recentFilter && t.RecentTicks <= 0) continue;                      // 最近
                if (MatchQuery(t, q)) picked.Add(t);
            }
            // 最近视图默认按时间倒序；点了表头就听表头的
            if (recentFilter && sortField.Length == 0) picked.Sort(CompareRecent);
            else if (sortField.Length > 0) picked.Sort(CompareBy);   // 按表头选的那列排

            view.Clear();
            for (int i = 0; i < picked.Count; i++) view.Add(picked[i]);

            if (emptyHint != null)
            {
                if (favFilter)
                {
                    emptyMsg.Text = "还没有收藏";
                    emptySub.Visibility = Visibility.Collapsed;
                }
                else if (recentFilter)
                {
                    emptyMsg.Text = "还没有播放记录";
                    emptySub.Visibility = Visibility.Collapsed;
                }
                else
                {
                    emptyMsg.Text = "把音乐文件夹拖进来";
                    emptySub.Visibility = Visibility.Visible;
                }
                emptyHint.Visibility = (view.Count == 0 && !albumMode) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (statText != null)
            {
                // 状态行右端跟着过滤走（搜索 / 钻取 / 我喜欢都算）
                statText.Text = (view.Count == all.Count) ? "共 " + all.Count + " 首"
                                                          : "显示 " + view.Count + " / " + all.Count + " 首";
            }
            if (list == null) return;
            if (sel != null && view.Contains(sel)) list.SelectedItem = sel;
            else if (current != null && view.Contains(current)) list.SelectedItem = current;
        }

        // 历史视图：一条流水一行，新的在最上面；顺序固定按时间倒序，不看 sortField
        private void RebuildHistoryView(string q, Track sel)
        {
            Dictionary<string, Track> map = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < all.Count; i++)
            {
                Track t = all[i];
                if (t == null || string.IsNullOrEmpty(t.FilePath)) continue;
                if (!map.ContainsKey(t.FilePath)) map[t.FilePath] = t;
            }

            List<Track> picked = new List<Track>();
            bool playingMarked = false;
            long totalSec = 0;                 // 合计只加「知道听了多久」的那种；不管搜索词，按整份历史算
            int knownCount = 0;
            for (int i = 0; i < history.Count; i++)
            {
                if (history[i].Seconds < 0) continue;
                totalSec += history[i].Seconds;
                knownCount++;
            }
            string curPath = current == null ? "" : (current.FilePath ?? "");
            for (int i = 0; i < history.Count; i++)
            {
                RecentItem h = history[i];
                Track t;
                if (!map.TryGetValue(h.Path, out t)) continue;      // 歌不在了：这行跳过，历史记录照留
                if (!MatchQuery(t, q)) continue;
                HistoryRow r = HistoryRow.Make(t, h.Time, h.Seconds);
                if (!playingMarked && curPath.Length > 0 &&
                    string.Equals(h.Path, curPath, StringComparison.OrdinalIgnoreCase))
                {
                    r.Playing = true;                               // 正在播的那条标出来（同曲多条只标最新一条）
                    playingMarked = true;
                }
                picked.Add(r);
            }

            view.Clear();
            for (int i = 0; i < picked.Count; i++) view.Add(picked[i]);

            if (emptyHint != null)
            {
                emptyMsg.Text = "还没有播放记录";
                emptySub.Visibility = Visibility.Collapsed;
                // 历史视图顶部那行已经说明空没空，中间再挂一句就重复了
                emptyHint.Visibility = (view.Count == 0 && !albumMode && viewKind != VkHistory)
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            if (statText != null)
            {
                statText.Text = q.Length == 0
                    ? "共 " + history.Count.ToString(CultureInfo.InvariantCulture) + " 条播放记录"
                    : "显示 " + view.Count.ToString(CultureInfo.InvariantCulture) + " / "
                      + history.Count.ToString(CultureInfo.InvariantCulture) + " 条";
            }
            if (histHint != null)
            {
                if (history.Count == 0) histHint.Text = "还没有播放记录";
                else if (view.Count == 0) histHint.Text = "没有匹配的记录（共 " + history.Count.ToString(CultureInfo.InvariantCulture) + " 条）";
                else
                {
                    DateTime earliest = history[history.Count - 1].Time;
                    string txt = "最近 " + history.Count.ToString(CultureInfo.InvariantCulture) + " 次播放，";
                    // 一条秒数都没有（旧 cfg）就不显示合计那截，别写个「一共听了 0 秒」糊弄人
                    if (knownCount > 0) txt += "一共听了 " + FmtTotal(totalSec) + "，";
                    txt += "最早 " + earliest.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                    histHint.Text = txt;
                }
            }
            if (list == null) return;
            if (sel != null && view.Contains(sel)) list.SelectedItem = sel;
        }

        // 清空历史：确认一次，连 cfg 里那份一起删
        private void ClearHistory()
        {
            if (history.Count == 0) { ShowInfo("还没有播放记录"); return; }
            MessageBoxResult r = MessageBox.Show(this,
                "共 " + history.Count.ToString(CultureInfo.InvariantCulture) + " 条播放记录会被清掉，cfg 里那份也一起删。继续？",
                "我的听歌历史", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (r != MessageBoxResult.OK) return;
            history.Clear();
            SaveConfig();
            SyncSideRows();
            RebuildView();
            if (viewKind == VkHeat) RedrawHeat();       // 第二十轮：清空后格子也要跟着空
            ShowInfo("听歌历史已清空");
        }

        // 文件是不是在这个目录（含子目录）底下：按路径前缀判断，跟 folderFilter 配套
        private static bool InFolder(Track t, string dir)
        {
            string fp = t.FilePath;
            if (fp == null) return false;
            string pre = dir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return fp.StartsWith(pre, StringComparison.OrdinalIgnoreCase);
        }

        private static int CompareRecent(Track a, Track b)
        {
            int c = b.RecentTicks.CompareTo(a.RecentTicks);     // 新的在前
            if (c != 0) return c;
            return string.Compare(a.FilePath ?? "", b.FilePath ?? "", StringComparison.OrdinalIgnoreCase);
        }

        // 三路匹配：原文 / 全拼 / 首字母，任一路包含就算命中
        private static bool MatchQuery(Track t, string q)
        {
            if (q.Length == 0) return true;
            string title = t.Title ?? "";
            string artist = t.Artist ?? "";
            string album = t.Album ?? "";
            if (title.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0) return true;
            if (artist.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0) return true;
            if (album.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0) return true;
            // 拼音那两路只对纯 ASCII 查询词有用；输汉字就走上面三路，别白算
            if (!IsAscii(q)) return false;
            string lq = q.ToLowerInvariant();
            if (PinYin.Full(title).IndexOf(lq, StringComparison.Ordinal) >= 0) return true;
            if (PinYin.Full(artist).IndexOf(lq, StringComparison.Ordinal) >= 0) return true;
            if (PinYin.Full(album).IndexOf(lq, StringComparison.Ordinal) >= 0) return true;
            if (PinYin.Initials(title).IndexOf(lq, StringComparison.Ordinal) >= 0) return true;
            if (PinYin.Initials(artist).IndexOf(lq, StringComparison.Ordinal) >= 0) return true;
            if (PinYin.Initials(album).IndexOf(lq, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        private static bool IsAscii(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] > 127) return false;
            }
            return true;
        }

        private static int CompareTrack(Track a, Track b)
        {
            int c = string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase);
            if (c != 0) return c;
            return string.Compare(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase);
        }

        private static int CompareOrder(Track a, Track b)
        {
            return a.Order.CompareTo(b.Order);
        }

        // 点列头：同一列翻了方向，换列就从升序开始
        private void OnHeaderClick(object sender, RoutedEventArgs e)
        {
            GridViewColumnHeader h = e.OriginalSource as GridViewColumnHeader;
            if (h == null || h.Column == null || gv == null) return;
            if (historyFilter) return;                 // 历史视图固定按时间倒序，点列头不改顺序
            // 用列下标取字段：♥ 和时间列是 CellTemplate，没有 DisplayMemberBinding 可读
            int ci = gv.Columns.IndexOf(h.Column);
            if (ci < 0 || colFields == null || ci >= colFields.Length) return;
            string field = colFields[ci];
            if (field == null || field.Length == 0) return;
            if (sortField == field) sortAsc = !sortAsc;
            else { sortField = field; sortAsc = true; }
            UpdateHeaderGlyphs();
            RebuildView();
        }

        // 表头文字带箭头。Header 是 object，原始文字自己记着，别在已有箭头上再拼一个
        private void UpdateHeaderGlyphs()
        {
            if (gv == null || colHeaders == null || colFields == null) return;
            for (int i = 0; i < gv.Columns.Count && i < colHeaders.Length; i++)
            {
                string txt = colHeaders[i];
                if (!histCols && sortField.Length > 0 && colFields[i] == sortField) txt += sortAsc ? " ▲" : " ▼";
                gv.Columns[i].Header = txt;
            }
        }

        // 按 sortField 取字段比；相等再按标题、文件路径兜底；降序整体取反
        private int CompareBy(Track a, Track b)
        {
            int c = 0;
            switch (sortField)
            {
                case "Title":
                    c = string.Compare(a.Title ?? "", b.Title ?? "", StringComparison.CurrentCultureIgnoreCase);
                    break;
                case "Artist":
                    c = string.Compare(a.Artist ?? "", b.Artist ?? "", StringComparison.CurrentCultureIgnoreCase);
                    break;
                case "Album":
                    c = string.Compare(a.Album ?? "", b.Album ?? "", StringComparison.CurrentCultureIgnoreCase);
                    break;
                case "Length":
                    c = a.Length.TotalSeconds.CompareTo(b.Length.TotalSeconds);
                    break;
                case "Fav":
                    c = (a.Fav ? 1 : 0).CompareTo(b.Fav ? 1 : 0);
                    break;
                case "RecentTicks":
                    c = a.RecentTicks.CompareTo(b.RecentTicks);
                    break;
            }
            if (c == 0) c = string.Compare(a.Title ?? "", b.Title ?? "", StringComparison.CurrentCultureIgnoreCase);
            if (c == 0) c = string.Compare(a.FilePath ?? "", b.FilePath ?? "", StringComparison.OrdinalIgnoreCase);
            return sortAsc ? c : -c;
        }

        // ============================ 视图切换 ============================
        // 五个视图共用一套：墙（专辑 / 歌手）换面板，列表类（歌曲 / 我喜欢 / 最近）只换过滤
        private void SwitchView(int kind)
        {
            viewKind = kind;
            bool wall = (kind == VkAlbum || kind == VkArtist);
            bool heat = (kind == VkHeat);
            albumMode = wall;
            if (kind != VkSongs) folderFilter = null;        // 文件夹钻取只属于歌曲列表，换视图就放开
            if (list != null) list.Visibility = (wall || heat) ? Visibility.Collapsed : Visibility.Visible;
            if (histBar != null) histBar.Visibility = (kind == VkHistory) ? Visibility.Visible : Visibility.Collapsed;
            if (albumPanel != null) albumPanel.Visibility = wall ? Visibility.Visible : Visibility.Collapsed;
            if (heatPanel != null) heatPanel.Visibility = heat ? Visibility.Visible : Visibility.Collapsed;
            if (heatTimer != null) heatTimer.Stop();

            if (wall)
            {
                // 进墙之前把钻取过滤清掉，要不点完歌手回列表还带着上一张专辑的条件
                if (kind == VkArtist) albumFilter = null;
                else artistFilter = null;
                BuildWall();
            }
            else
            {
                if (kind == VkSongs)
                {
                    favFilter = false;
                    recentFilter = false;
                    historyFilter = false;
                }
                else if (kind == VkFav)
                {
                    albumFilter = null;
                    artistFilter = null;
                    favFilter = true;
                    recentFilter = false;
                    historyFilter = false;
                }
                else if (kind == VkHistory)
                {
                    albumFilter = null;
                    artistFilter = null;
                    favFilter = false;
                    recentFilter = false;
                    historyFilter = true;
                }
                else if (kind == VkHeat)
                {
                    // 热力图不带任何过滤，跟历史视图一样全清；搜索框也清掉，别让隐藏的列表带着词
                    albumFilter = null;
                    artistFilter = null;
                    favFilter = false;
                    recentFilter = false;
                    historyFilter = false;
                    if (search != null) search.Text = "";
                }
                else
                {
                    albumFilter = null;
                    artistFilter = null;
                    favFilter = false;
                    recentFilter = true;
                    historyFilter = false;
                }
                if (heat) RedrawHeat();                              // 热力图不建列、不重建列表，格子自己画
                else
                {
                    BuildColumns(kind == VkRecent, kind == VkHistory);   // 最近换时间列；历史单独一套五列
                    RebuildView();
                }
            }
            SyncViewButtons();
        }

        private void ShowAlbums()
        {
            SwitchView(VkAlbum);
            ShowInfo("共 " + (albumWall == null ? 0 : albumWall.Children.Count) + " 张专辑");
        }

        // 点某张专辑：切回歌曲视图，只留这张
        private void ShowSongs(string album)
        {
            artistFilter = null;
            folderFilter = null;
            albumFilter = album;
            SwitchView(VkSongs);
            ShowInfo("专辑：" + (string.IsNullOrEmpty(album) ? "未知专辑" : album) + "，" + view.Count + " 首");
        }

        // 点某个歌手：同上，走 artistFilter
        private void ShowArtistSongs(string artist)
        {
            albumFilter = null;
            folderFilter = null;
            artistFilter = artist;
            SwitchView(VkSongs);
            ShowInfo("歌手：" + (string.IsNullOrEmpty(artist) ? "未知歌手" : artist) + "，" + view.Count + " 首");
        }

        private void ShowAllSongs()
        {
            albumFilter = null;
            artistFilter = null;
            folderFilter = null;             // 「歌曲」= 整个库
            SwitchView(VkSongs);
            ShowInfo("共 " + all.Count + " 首");
        }

        private void ShowFav()
        {
            SwitchView(VkFav);
            ShowInfo(view.Count == 0 ? "还没有收藏" : "我喜欢：" + view.Count + " 首");
        }

        private void ShowRecent()
        {
            SwitchView(VkRecent);
            ShowInfo(view.Count == 0 ? "还没有播放记录" : "最近播放：" + view.Count + " 首");
        }

        private void ShowHistory()
        {
            SwitchView(VkHistory);
            ShowInfo(view.Count == 0 ? "还没有播放记录" : "听歌历史：" + view.Count + " 条");
        }

        // 第二十轮：整块热力图，列表和历史条都收起来
        private void ShowHeat()
        {
            int days = HeatDayCount();
            SwitchView(VkHeat);
            ShowInfo("听歌热力图：" + days.ToString(CultureInfo.InvariantCulture) + " 天");
        }

        // ============================ 第二十轮：热力图 ============================
        // 一列一周、一行一个星期一…星期天；从本周一往前 52 周，末尾一列是本周
        private void RedrawHeat()
        {
            if (heatCanvas == null || heatMonth == null || heatLegend == null) return;
            heatCanvas.Children.Clear();
            heatMonth.Children.Clear();
            heatLegend.Children.Clear();

            SortedDictionary<DateTime, HeatDay> days = CollectHeatDays();

            bool empty = (history.Count == 0);
            if (empty && heatHint != null) heatHint.Text = "过去一年还没有听歌记录";
            heatCanvas.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            heatMonth.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            heatLegend.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            if (heatEmpty != null) heatEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            if (empty) return;

            DateTime today = DateTime.Today;
            DateTime monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));

            // 格子边长：先按宽度算（26 左边星期留白 / 8 右边空隙 / 2 格间距），再按高度夹
            double cw = heatCanvas.ActualWidth;
            double ch = heatCanvas.ActualHeight;
            int weeks = 53;
            DateTime start = monday.AddDays(-52 * 7);
            int cell = (int)Math.Floor((cw - 26 - 8 - 52 * 2) / 53.0);
            int byH = (int)Math.Floor((ch - 8) / 7.0) - 2;
            if (byH < cell) cell = byH;
            if (cell < 6)
            {
                // 窗口拖得很窄：只画最近 26 周，重算一遍
                weeks = 26;
                start = monday.AddDays(-25 * 7);
                cell = (int)Math.Floor((cw - 26 - 8 - 25 * 2) / 26.0);
                if (byH < cell) cell = byH;
            }
            if (cell < 6) cell = 6;
            if (cell > 14) cell = 14;

            if (heatHint != null)
            {
                string range = (weeks == 53 ? "过去一年" : "最近 26 周");
                string cnt = days.Count.ToString(CultureInfo.InvariantCulture);
                // 旧 cfg 里一条时长都没有时别写「共听了 0s」
                heatHint.Text = heatTotalSec > 0
                    ? range + "共听了 " + FmtTotal(heatTotalSec) + "，有记录 " + cnt + " 天"
                    : range + "有记录 " + cnt + " 天";
            }

            int step = cell + 2;
            const int left = 26;
            // 一整年只有 7 行，格子小的时候整块贴在顶上很空，竖直居中
            int blockH = 7 * step - 2;
            int topOff = (int)Math.Max(0, (ch - blockH) / 2.0);
            string[] wkNames = { "一", "二", "三", "四", "五", "六", "日" };
            int lastLabelCol = -99;

            for (int col = 0; col < weeks; col++)
            {
                DateTime colMon = start.AddDays(col * 7);
                for (int row = 0; row < 7; row++)
                {
                    DateTime d = colMon.AddDays(row);
                    if (d > today) continue;                       // 今天的后半周还没到，不画

                    HeatDay hd;
                    bool has = days.TryGetValue(d, out hd);

                    Border b = new Border();
                    b.Width = cell;
                    b.Height = cell;
                    b.CornerRadius = new CornerRadius(2);
                    b.Background = HeatBrush(has ? hd : null);
                    b.ToolTip = HeatTip(d, has ? hd : null);
                    if (d == today)
                    {
                        b.BorderBrush = P.Accent;                  // 今天那格加一圈青边
                        b.BorderThickness = new Thickness(1);
                    }
                    Canvas.SetLeft(b, left + col * step);
                    Canvas.SetTop(b, topOff + row * step);
                    heatCanvas.Children.Add(b);

                    // 左边那行小字：一 / 三 / 五 / 日
                    if (col == 0 && (row == 0 || row == 2 || row == 4 || row == 6))
                    {
                        TextBlock wt = new TextBlock();
                        wt.Text = wkNames[row];
                        wt.FontSize = 10;
                        wt.Foreground = P.Sub;
                        wt.Width = 18;
                        wt.TextAlignment = TextAlignment.Right;
                        Canvas.SetLeft(wt, 0);
                        Canvas.SetTop(wt, topOff + row * step + (cell - 14) / 2.0);
                        heatCanvas.Children.Add(wt);
                    }
                }

                // 月份：这一列的星期一落在本月 1～7 号，且离上一个标签至少 3 列
                if (colMon.Day <= 7 && col - lastLabelCol >= 3)
                {
                    lastLabelCol = col;
                    TextBlock mt = new TextBlock();
                    mt.Text = colMon.Month.ToString(CultureInfo.InvariantCulture) + "月";
                    mt.FontSize = 10;
                    mt.Foreground = P.Sub;
                    mt.Width = 30;
                    Canvas.SetLeft(mt, left + col * step);
                    Canvas.SetTop(mt, 1);
                    heatMonth.Children.Add(mt);
                }
            }

            // 底部图例：少 ■■■■■ 多
            heatLegend.Margin = new Thickness(left, 6, 0, 0);
            heatLegend.Children.Add(HeatLegendText("少"));
            SolidColorBrush[] ramp = { P.Ctrl, P.Heat1, P.Heat2, P.Heat3, P.Heat4 };
            for (int i = 0; i < ramp.Length; i++)
            {
                Border sq = new Border();
                sq.Width = cell;
                sq.Height = cell;
                sq.CornerRadius = new CornerRadius(2);
                sq.Background = ramp[i];
                sq.Margin = new Thickness(i == 0 ? 6 : 3, 0, 0, 0);
                sq.VerticalAlignment = VerticalAlignment.Center;
                heatLegend.Children.Add(sq);
            }
            heatLegend.Children.Add(HeatLegendText("多"));
        }

        private static TextBlock HeatLegendText(string s)
        {
            TextBlock tb = new TextBlock();
            tb.Text = s;
            tb.FontSize = 10;
            tb.Foreground = P.Sub;
            tb.VerticalAlignment = VerticalAlignment.Center;
            tb.Margin = new Thickness(6, 0, 0, 0);
            return tb;
        }

        // 一天一格的颜色：没记录用 Ctrl；有记录按当天已知时长分四档
        private static SolidColorBrush HeatBrush(HeatDay hd)
        {
            if (hd == null || hd.Count == 0) return P.Ctrl;
            long s = hd.Seconds;
            if (s < 5 * 60) return P.Heat1;
            if (s < 30 * 60) return P.Heat2;
            if (s < 90 * 60) return P.Heat3;
            return P.Heat4;
        }

        // 每格的提示：11-23 周日 · 3 次 · 12m（有未知秒数的那种再补一句）
        private static string HeatTip(DateTime d, HeatDay hd)
        {
            string[] wkNames = { "一", "二", "三", "四", "五", "六", "日" };
            int n = hd == null ? 0 : hd.Count;
            long s = hd == null ? 0 : hd.Seconds;
            string txt = d.ToString("MM-dd", CultureInfo.InvariantCulture) + " 周" + wkNames[((int)d.DayOfWeek + 6) % 7] +
                         " · " + n.ToString(CultureInfo.InvariantCulture) + " 次 · " +
                         (s <= 0 ? "时长未知" : FmtTotal(s));
            if (hd != null && hd.Unknown > 0)
                txt += "（" + hd.Unknown.ToString(CultureInfo.InvariantCulture) + " 条时长未知）";
            return txt;
        }

        private void SyncViewButtons()
        {
            // 批量按钮只在墙（专辑 / 歌手）上出现，现在挂在顶栏
            bool wall = (viewKind == VkAlbum || viewKind == VkArtist);
            if (coverBatchBtn != null)
                coverBatchBtn.Visibility = wall ? Visibility.Visible : Visibility.Collapsed;
            if (lyricBatchBtn != null)
                lyricBatchBtn.Visibility = wall ? Visibility.Visible : Visibility.Collapsed;
            SyncSideRows();
        }

        // 墙在显示时重建（专辑 / 歌手各一面），Merge / 删歌 / 刷新都走这里
        private void BuildWall()
        {
            if (!albumMode) return;
            if (viewKind == VkArtist) BuildArtistWall();
            else BuildAlbumWall();
        }

        private void BuildAlbumWall()
        {
            if (albumWall == null) return;
            albumWall.Children.Clear();
            albumCoverSlots.Clear();                    // 整墙重建，旧的 Image 都作废

            Dictionary<string, List<Track>> map = new Dictionary<string, List<Track>>(StringComparer.OrdinalIgnoreCase);
            List<string> order = new List<string>();
            for (int i = 0; i < all.Count; i++)
            {
                Track t = all[i];
                string key = string.IsNullOrWhiteSpace(t.Album) ? "" : t.Album;
                List<Track> bucket;
                if (!map.TryGetValue(key, out bucket))
                {
                    bucket = new List<Track>();
                    map[key] = bucket;
                    order.Add(key);
                }
                bucket.Add(t);
            }

            for (int i = 0; i < order.Count; i++)
                albumWall.Children.Add(MakeWallBlock(order[i], map[order[i]], false));
        }

        // 歌手墙：照专辑墙抄一遍，只是按 Artist 分组
        private void BuildArtistWall()
        {
            if (albumWall == null) return;
            albumWall.Children.Clear();
            artistCoverSlots.Clear();

            Dictionary<string, List<Track>> map = new Dictionary<string, List<Track>>(StringComparer.OrdinalIgnoreCase);
            List<string> order = new List<string>();
            for (int i = 0; i < all.Count; i++)
            {
                Track t = all[i];
                string key = ArtistKey(t.Artist);
                List<Track> bucket;
                if (!map.TryGetValue(key, out bucket))
                {
                    bucket = new List<Track>();
                    map[key] = bucket;
                    order.Add(key);
                }
                bucket.Add(t);
            }

            for (int i = 0; i < order.Count; i++)
                albumWall.Children.Add(MakeWallBlock(order[i], map[order[i]], true));
        }

        private StackPanel MakeWallBlock(string key, List<Track> songs, bool artist)
        {
            string unknown = artist ? "未知歌手" : "未知专辑";
            StackPanel block = new StackPanel();
            block.Width = 132;
            block.Margin = new Thickness(0, 0, 14, 14);
            block.Background = Brushes.Transparent;      // 不设点不到
            block.Cursor = Cursors.Hand;
            block.ToolTip = string.IsNullOrEmpty(key) ? unknown : key;

            Border box = new Border();
            box.Width = 128;
            box.Height = 128;
            box.Background = P.Ctrl;
            box.BorderBrush = P.Border;
            box.BorderThickness = new Thickness(1);
            box.CornerRadius = new CornerRadius(3);
            box.ClipToBounds = true;

            Grid g = new Grid();
            box.Child = g;

            Image img = new Image();
            img.Stretch = Stretch.UniformToFill;
            img.Visibility = Visibility.Collapsed;
            g.Children.Add(img);
            if (artist) artistCoverSlots[key ?? ""] = img;
            else albumCoverSlots[key ?? ""] = img;       // 批量搜到图时按专辑名找回这一块

            TextBlock ph = new TextBlock();
            ph.Text = "♪";
            ph.Foreground = P.Sub;
            ph.FontSize = 30;
            ph.HorizontalAlignment = HorizontalAlignment.Center;
            ph.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(ph);

            // 封面读失败 / 没有封面就留 ♪ 占位，不抛
            try
            {
                // 先内嵌，再同目录同名 jpg / cover.jpg；一张都没有才留 ♪
                byte[] cv = null;
                for (int i = 0; i < songs.Count; i++)
                {
                    cv = Tagger.ReadCover(songs[i].FilePath);
                    if (cv == null || cv.Length == 0) cv = ReadSidecarCover(songs[i].FilePath);
                    if (cv != null && cv.Length > 0) break;
                }
                if (cv != null && cv.Length > 0)
                {
                    using (MemoryStream ms = new MemoryStream(cv))
                    {
                        BitmapImage bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.DecodePixelWidth = 256;
                        bi.StreamSource = ms;
                        bi.EndInit();
                        bi.Freeze();
                        img.Source = bi;
                        img.Visibility = Visibility.Visible;
                        ph.Visibility = Visibility.Collapsed;
                    }
                }
            }
            catch
            {
            }
            block.Children.Add(box);

            TextBlock name = new TextBlock();
            name.Text = string.IsNullOrEmpty(key) ? unknown : key;
            name.Foreground = P.Text;
            name.FontSize = 14;
            name.TextAlignment = TextAlignment.Center;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.Margin = new Thickness(0, 8, 0, 0);
            block.Children.Add(name);

            TextBlock cnt = new TextBlock();
            cnt.Text = songs.Count + " 首";
            cnt.Foreground = P.Sub;
            cnt.FontSize = 11;
            cnt.TextAlignment = TextAlignment.Center;
            cnt.Margin = new Thickness(0, 2, 0, 0);
            block.Children.Add(cnt);

            string k = key;                              // 闭包拷一份
            if (artist) block.MouseLeftButtonUp += delegate { ShowArtistSongs(k); };
            else block.MouseLeftButtonUp += delegate { ShowSongs(k); };
            block.ContextMenu = BuildWallItemMenu(k, songs, artist);   // 右键不改选中项，列表那边才需要
            return block;
        }

        // 墙块右键：专辑 / 歌手共用，文案按 artist 换一套
        private ContextMenu BuildWallItemMenu(string key, List<Track> songs, bool artist)
        {
            ContextMenu cm = NewMenu();
            cm.Background = P.Bar;
            cm.Foreground = P.Text;
            cm.BorderBrush = P.Border;

            string k = key ?? "";
            List<Track> src = songs;
            string who = artist ? "这位" : "这张";
            string unknown = artist ? "未知歌手" : "未知专辑";

            MenuItem miPlay = new MenuItem();
            miPlay.Header = artist ? "播放这位的第一首" : "播放这张";
            miPlay.Foreground = P.Text;
            miPlay.Click += delegate
            {
                if (src == null || src.Count == 0) return;
                PlayTrack(src[0]);                       // 只播第一首，播放队列行为不动
            };

            MenuItem miOnly = new MenuItem();
            miOnly.Header = "只看" + who;
            miOnly.Foreground = P.Text;
            miOnly.Click += delegate
            {
                if (artist) ShowArtistSongs(k);
                else ShowSongs(k);
            };

            MenuItem miCover = new MenuItem();
            miCover.Header = "搜索" + who + "的全部封面";
            miCover.Foreground = P.Text;
            miCover.Click += delegate
            {
                if (artist) SearchArtistCovers(src);
                else SearchAlbumCover(k, src);
            };

            MenuItem miLyric = new MenuItem();
            miLyric.Header = "搜索" + who + "的全部歌词";
            miLyric.Foreground = P.Text;
            miLyric.Click += delegate { SearchGroupLyrics(src); };

            MenuItem miReveal = new MenuItem();
            miReveal.Header = "打开所在文件夹";
            miReveal.Foreground = P.Text;
            miReveal.Click += delegate
            {
                if (src == null || src.Count == 0) return;
                RevealPath(src[0].FilePath);
            };

            MenuItem miRemove = new MenuItem();
            miRemove.Header = "从列表移除" + who;
            miRemove.Foreground = P.Text;
            miRemove.Click += delegate { RemoveGroup(k, src, artist); };

            MenuItem miAll = new MenuItem();
            miAll.Header = "显示全部歌曲";
            miAll.Foreground = P.Text;
            miAll.Click += delegate { ShowAllSongs(); };

            cm.Items.Add(miPlay);
            cm.Items.Add(miOnly);
            cm.Items.Add(miCover);
            cm.Items.Add(miLyric);
            cm.Items.Add(new Separator());
            cm.Items.Add(miAll);
            cm.Items.Add(miReveal);
            cm.Items.Add(miRemove);
            return cm;
        }

        // 墙的空白处右键：块自己带菜单，点块上不会走到这里
        private ContextMenu BuildWallMenu()
        {
            ContextMenu cm = NewMenu();
            cm.Background = P.Bar;
            cm.Foreground = P.Text;
            cm.BorderBrush = P.Border;

            MenuItem miCover = new MenuItem();
            miCover.Header = "搜索全部封面";
            miCover.Foreground = P.Text;
            miCover.Click += delegate { OnCoverBatchClick(); };

            MenuItem miLyric = new MenuItem();
            miLyric.Header = "搜索所有歌词";
            miLyric.Foreground = P.Text;
            miLyric.Click += delegate { OnLyricBatchClick(); };

            MenuItem miAll = new MenuItem();
            miAll.Header = "显示全部歌曲";
            miAll.Foreground = P.Text;
            miAll.Click += delegate { ShowAllSongs(); };

            MenuItem miRefresh = new MenuItem();
            miRefresh.Header = "刷新这面墙";
            miRefresh.Foreground = P.Text;
            miRefresh.Click += delegate
            {
                BuildWall();
                ShowInfo("共 " + (albumWall == null ? 0 : albumWall.Children.Count) + " 张专辑");
            };

            cm.Items.Add(miCover);
            cm.Items.Add(miLyric);
            cm.Items.Add(miAll);
            cm.Items.Add(miRefresh);
            return cm;
        }

        // ============================ 批量搜封面 ============================
        // 一条作业：入队时把字段拷好，后台线程不碰 Track，也不碰 ObservableCollection
        private sealed class CoverJob
        {
            public string Path;
            public string Key;          // 专辑 key（"" = 未知专辑）
            public string Title;
            public string Artist;
            public TimeSpan Length;
            public bool HasLength;
        }

        private static CoverJob MakeJob(Track t)
        {
            CoverJob j = new CoverJob();
            j.Path = t.FilePath;
            j.Key = string.IsNullOrWhiteSpace(t.Album) ? "" : t.Album;
            j.Title = t.Title;
            j.Artist = t.Artist;
            j.Length = t.Length;
            j.HasLength = t.HasLength;
            return j;
        }

        // 顶栏那个按钮：没在跑就整库排队，在跑就置停止标志
        private void OnCoverBatchClick()
        {
            if (coverBatchRunning)
            {
                coverBatchCancel = true;
                if (coverBatchBtn != null)
                {
                    coverBatchBtn.Content = "正在停止…";
                    coverBatchBtn.IsEnabled = false;      // 当前这首的请求可能还在路上，别让人连点
                }
                ShowInfo("正在停止搜索……");
                return;
            }
            if (!autoCover) { ShowInfo("自动搜索封面已关闭"); return; }
            if (all.Count == 0) { ShowInfo("还没有歌曲"); return; }

            List<string> keys = new List<string>();
            HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < all.Count; i++)
            {
                string k = string.IsNullOrWhiteSpace(all[i].Album) ? "" : all[i].Album;
                if (known.Add(k)) keys.Add(k);
            }
            StartCoverBatch(keys);
        }

        // 单张专辑（右键第三项）：排进队列，命中一张就停由 CoverBatchWorker 的 albumDone 负责
        private void SearchAlbumCover(string key, List<Track> songs)
        {
            if (songs == null || songs.Count == 0) return;
            if (!autoCover) { ShowInfo("自动搜索封面已关闭"); return; }
            List<string> one = new List<string>();
            one.Add(key ?? "");
            StartCoverBatch(one);
        }

        // 专辑版：先把这张专辑里的歌挑出来，再交给按曲目排队的那个
        private void StartCoverBatch(List<string> albumKeys)
        {
            if (albumKeys == null || albumKeys.Count == 0) return;
            List<Track> targets = new List<Track>();
            for (int a = 0; a < albumKeys.Count; a++)
            {
                string key = albumKeys[a] == null ? "" : albumKeys[a];
                for (int i = 0; i < all.Count; i++)
                {
                    Track t = all[i];
                    if (t == null || string.IsNullOrEmpty(t.FilePath)) continue;
                    string k = string.IsNullOrWhiteSpace(t.Album) ? "" : t.Album;
                    if (!string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) continue;
                    targets.Add(t);
                }
            }
            StartCoverBatchForTracks(targets);
        }

        // 按曲目排队（歌手墙的「搜这位的全部封面」直接用这个）
        private void StartCoverBatchForTracks(List<Track> songs)
        {
            if (songs == null || songs.Count == 0) return;
            if (!autoCover) { ShowInfo("自动搜索封面已关闭"); return; }

            int added = 0;
            lock (coverBatchLock)
            {
                if (!coverBatchRunning)
                {
                    coverBatchQueue.Clear();
                    coverBatchJobs.Clear();
                    coverBatchQueued.Clear();
                    coverBatchAlbumDone.Clear();
                    coverBatchTotal = 0;
                    coverBatchDone = 0;
                    coverBatchHit = 0;
                    coverBatchMiss = 0;
                    coverBatchSkip = 0;
                    coverBatchMissNames.Clear();
                }
                for (int i = 0; i < songs.Count; i++)
                {
                    Track t = songs[i];
                    if (t == null || string.IsNullOrEmpty(t.FilePath)) continue;
                    if (coverBatchQueued.Contains(t.FilePath)) continue;
                    if (HasCoverFile(t.FilePath)) continue;      // 旁边已经有图，不用搜
                    coverBatchQueued.Add(t.FilePath);
                    coverBatchJobs[t.FilePath] = MakeJob(t);
                    coverBatchQueue.Enqueue(t.FilePath);
                    coverBatchTotal++;
                    added++;
                }
            }

            if (coverBatchRunning)
            {
                if (added > 0) ShowInfo("已加入队列 " + added + " 首，剩 " + coverBatchQueue.Count + " 首在排队");
                return;
            }
            if (added == 0) { ShowInfo("没有需要搜封面的曲目"); return; }

            coverBatchRunning = true;
            coverBatchCancel = false;
            if (coverBatchBtn != null)
            {
                coverBatchBtn.Content = "停止搜索";
                coverBatchBtn.IsEnabled = true;
            }
            ShowInfo("搜索封面 0/" + coverBatchTotal);
            Thread th = new Thread(CoverBatchWorker);
            th.IsBackground = true;
            th.Start();
        }

        // 后台线程：一首一首来，队列空了或按了停止就收尾
        private void CoverBatchWorker()
        {
            while (!coverBatchCancel)
            {
                CoverJob job = null;
                lock (coverBatchLock)
                {
                    if (coverBatchCancel || coverBatchQueue.Count == 0) break;
                    string path = coverBatchQueue.Dequeue();
                    if (!coverBatchJobs.TryGetValue(path, out job)) job = null;
                    if (job != null) coverBatchJobs.Remove(path);
                }
                if (job == null) continue;

                int done = Interlocked.Increment(ref coverBatchDone);
                int total = coverBatchTotal;

                byte[] fresh = null;      // 这一首新搜到并写盘成功的图
                int kind = 2;             // 0 命中 / 1 没找到 / 2 跳过
                try
                {
                    if (coverBatchAlbumDone.Contains(job.Key))
                    {
                        kind = 2;                                   // 这张已经搜到一张了，剩下的不用再发请求
                    }
                    else
                    {
                        byte[] local = null;
                        try
                        {
                            local = Tagger.ReadCover(job.Path);
                            if (local == null || local.Length == 0) local = ReadSidecarCover(job.Path);
                        }
                        catch { local = null; }

                        if (local != null && local.Length > 0)
                        {
                            coverBatchAlbumDone.Add(job.Key);        // 本来就有图，这张到此为止
                            kind = 2;
                        }
                        else
                        {
                            byte[] got = null;
                            try
                            {
                                string url;
                                if (LrcSearch.FindCover(job.Title, job.Artist, job.Length, job.HasLength, out url))
                                    got = LrcSearch.GetBytes(url);
                            }
                            catch { got = null; }                    // 断网 / 超时 / 无结果都算没找到

                            if (got != null && got.Length > 1024)
                            {
                                string cj = MediaCachePath("cover", job.Path, ".jpg");
                                bool ok = false;
                                try
                                {
                                    if (cj != null && !File.Exists(cj)) File.WriteAllBytes(cj, got);
                                    ok = true;
                                }
                                catch { ok = false; }                // 只读盘 / 沙箱写不进去，当没搜到

                                if (ok)
                                {
                                    coverBatchAlbumDone.Add(job.Key);
                                    fresh = got;
                                    kind = 0;
                                }
                                else kind = 1;
                            }
                            else kind = 1;
                        }
                    }
                }
                catch { kind = 1; }

                if (kind == 0) Interlocked.Increment(ref coverBatchHit);
                else if (kind == 1)
                {
                    Interlocked.Increment(ref coverBatchMiss);
                    string who = (string.IsNullOrEmpty(job.Artist) ? "" : job.Artist.Trim() + " - ")
                               + (job.Title == null ? "" : job.Title.Trim());
                    lock (coverBatchLock) coverBatchMissNames.Add(who.Trim().Length == 0 ? Path.GetFileName(job.Path) : who);
                }
                else Interlocked.Increment(ref coverBatchSkip);

                string jobPath = job.Path;
                string jobKey = job.Key;
                byte[] pic = fresh;
                int d = done;
                int tt = total;
                Dispatcher.BeginInvoke(new Action(delegate()
                {
                    if (pic != null)
                    {
                        // 播放条正放着这首就顺手换图；写盘后别再回 LoadCover，会再触发一次单曲搜索
                        if (current != null && string.Equals(current.FilePath, jobPath, StringComparison.OrdinalIgnoreCase))
                            ShowCoverBytes(pic);
                        RefreshAlbumBlock(jobKey);
                    }
                    if (coverBatchRunning) ShowInfo("搜索封面 " + d + "/" + tt);
                }));
            }

            Dispatcher.BeginInvoke(new Action(delegate()
            {
                bool stopped = coverBatchCancel;
                int hit = coverBatchHit;
                int miss = coverBatchMiss;
                int skip = coverBatchSkip;

                coverBatchRunning = false;
                coverBatchCancel = false;
                lock (coverBatchLock)
                {
                    coverBatchQueue.Clear();
                    coverBatchJobs.Clear();
                    coverBatchQueued.Clear();
                }
                coverBatchAlbumDone.Clear();
                if (coverBatchBtn != null)
                {
                    coverBatchBtn.Content = "搜索全部封面";
                    coverBatchBtn.IsEnabled = true;
                }

                string msg = (stopped ? "已停止 · " : "") + "搜到 " + hit + " 张";
                if (miss > 0)
                {
                    msg += "，" + miss + " 首没找到";
                    string[] bad;
                    lock (coverBatchLock) bad = coverBatchMissNames.ToArray();
                    int showN = Math.Min(2, bad.Length);
                    if (showN > 0)
                    {
                        msg += "：" + string.Join("、", bad, 0, showN);
                        if (bad.Length > showN) msg += " 等 " + bad.Length + " 首";
                    }
                }
                if (skip > 0) msg += "，跳过 " + skip + " 首";
                ShowInfo(msg);

                // 批量结束后当前这首若还没图，补一次单曲搜索（此时批量标志已清，不会互相挡）
                if (current != null && autoCover && (coverBytes == null || coverBytes.Length == 0)) StartAutoCover(current);
            }));
        }

        // 只换这一块的图，不重建整墙（BuildAlbumWall 会清 Children、丢滚动位置）
        private void RefreshAlbumBlock(string key)
        {
            string k = key == null ? "" : key;
            Image img;
            if (albumCoverSlots == null || !albumCoverSlots.TryGetValue(k, out img) || img == null) return;

            byte[] cv = null;
            for (int i = 0; i < all.Count; i++)
            {
                Track t = all[i];
                if (t == null) continue;
                string tk = string.IsNullOrWhiteSpace(t.Album) ? "" : t.Album;
                if (!string.Equals(tk, k, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    cv = Tagger.ReadCover(t.FilePath);
                    if (cv == null || cv.Length == 0) cv = ReadSidecarCover(t.FilePath);
                }
                catch { cv = null; }
                if (cv != null && cv.Length > 0) break;
            }
            if (cv == null || cv.Length == 0) return;           // 还是没有就保持 ♪

            try
            {
                BitmapImage bi;
                using (MemoryStream ms = new MemoryStream(cv))
                {
                    bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.DecodePixelWidth = 256;
                    bi.StreamSource = ms;
                    bi.EndInit();
                    bi.Freeze();
                }
                img.Source = bi;
                img.Visibility = Visibility.Visible;
                Grid g = img.Parent as Grid;                    // 顺手把底下的 ♪ 收起来
                if (g != null)
                {
                    for (int i = 0; i < g.Children.Count; i++)
                    {
                        TextBlock tb = g.Children[i] as TextBlock;
                        if (tb != null) tb.Visibility = Visibility.Collapsed;
                    }
                }
            }
            catch { }
        }

        // 便宜的判断：只看 sidecar，内嵌封面交给后台线程读（点一下别卡界面）
        private static bool HasCoverFile(string audioPath)
        {
            if (string.IsNullOrEmpty(audioPath)) return false;
            try
            {
                string dir = Path.GetDirectoryName(audioPath);
                if (string.IsNullOrEmpty(dir)) return false;
                string bare = Path.GetFileNameWithoutExtension(audioPath);
                if (File.Exists(Path.Combine(dir, bare + ".jpg"))) return true;
                if (File.Exists(Path.Combine(dir, bare + ".png"))) return true;
                if (File.Exists(Path.Combine(dir, "cover.jpg"))) return true;
                if (File.Exists(Path.Combine(dir, "folder.jpg"))) return true;
            }
            catch { }
            return false;
        }

        // ============================ 批量搜歌词 ============================
        // 跟封面那套完全分开：各自的 running / cancel / 按钮，谁也不改谁
        private void OnLyricBatchClick()
        {
            if (lyricBatchRunning)
            {
                lyricBatchCancel = true;
                if (lyricBatchBtn != null)
                {
                    lyricBatchBtn.Content = "正在停止…";
                    lyricBatchBtn.IsEnabled = false;
                }
                ShowInfo("正在停止搜索……");
                return;
            }
            StartLyricBatch();
        }

        private void StartLyricBatch()
        {
            StartLyricBatchFor(new List<Track>(all));
        }

        // 只排给定的这几首（歌手墙右键用）；正在跑就别插队，队列不是线程安全的
        private void StartLyricBatchFor(List<Track> songs)
        {
            if (songs == null || songs.Count == 0) return;
            if (lyricBatchRunning) { ShowInfo("正在搜歌词，等这一轮跑完"); return; }
            lyricBatchQueue.Clear();
            for (int i = 0; i < songs.Count; i++)
            {
                Track t = songs[i];
                if (t == null || string.IsNullOrEmpty(t.FilePath)) continue;
                if (HasLyricFile(t.FilePath)) continue;         // 同名 lrc / LRC 子目录里已经有
                lyricBatchQueue.Enqueue(t);
            }
            if (lyricBatchQueue.Count == 0) { ShowInfo("这几首都已经有歌词"); return; }

            lyricBatchCancel = false;
            lyricBatchRunning = true;
            lyricBatchTotal = lyricBatchQueue.Count;
            lyricBatchDone = 0;
            if (lyricBatchBtn != null)
            {
                lyricBatchBtn.Content = "停止搜索";
                lyricBatchBtn.IsEnabled = true;
            }
            ShowInfo("搜索歌词 0/" + lyricBatchTotal);
            Thread th = new Thread(LyricBatchWorker);
            th.IsBackground = true;
            th.Start();
        }

        // 有 lrc 文件或者有内嵌歌词，都算「已经有歌词」
        private static bool HasLyricFile(string audioPath)
        {
            if (string.IsNullOrEmpty(audioPath)) return false;
            try
            {
                if (!string.IsNullOrEmpty(LyricParser.ReadLrcFile(audioPath))) return true;
            }
            catch { }
            try
            {
                if (!string.IsNullOrEmpty(LyricParser.ReadEmbedded(audioPath))) return true;
            }
            catch { }
            return false;
        }

        private void LyricBatchWorker()
        {
            int hit = 0;
            int miss = 0;
            List<string> missNames = new List<string>();     // 没找到的名字，结束时报出来
            while (!lyricBatchCancel)
            {
                Track t = null;
                if (lyricBatchQueue.Count == 0) break;
                t = lyricBatchQueue.Dequeue();
                if (t == null) continue;

                string lrc = null;
                string err = null;
                string dg = "";
                try { LrcSearch.FindAny(t.Title, t.Artist, t.Length, t.HasLength, out lrc, out err, out dg); }
                catch { lrc = null; }

                bool ok = false;
                if (!string.IsNullOrEmpty(lrc))
                {
                    string cacheLrc = MediaCachePath("lyric", t.FilePath, ".lrc");
                    try
                    {
                        if (cacheLrc == null) throw new IOException("缓存目录建不起来");
                        File.WriteAllText(cacheLrc, lrc, new UTF8Encoding(false));
                        ok = true;
                    }
                    catch { }                                    // 写不进去当没搜到，静默继续
                }
                if (ok) hit++;
                else
                {
                    miss++;
                    string who = (string.IsNullOrEmpty(t.Artist) ? "" : t.Artist.Trim() + " - ")
                               + (t.Title == null ? "" : t.Title.Trim());
                    missNames.Add(who.Trim().Length == 0 ? Path.GetFileName(t.FilePath) : who);
                }

                Track tk = t;                                    // 闭包拷一份
                bool saved = ok;
                Dispatcher.BeginInvoke(new Action(delegate()
                {
                    lyricBatchDone = hit + miss;
                    if (lyricBatchRunning) ShowInfo("搜索歌词 " + lyricBatchDone + "/" + lyricBatchTotal);
                    // 正在播的就是这首，立刻把面板换掉
                    if (saved && current != null && string.Equals(current.FilePath, tk.FilePath, StringComparison.OrdinalIgnoreCase))
                        LoadLyrics(current);
                }));
            }

            Dispatcher.BeginInvoke(new Action(delegate()
            {
                bool stopped = lyricBatchCancel;
                lyricBatchRunning = false;
                lyricBatchCancel = false;
                lyricBatchQueue.Clear();
                if (lyricBatchBtn != null)
                {
                    lyricBatchBtn.Content = "搜索所有歌词";
                    lyricBatchBtn.IsEnabled = true;
                }
                string msg = (stopped ? "已停止 · " : "") + "歌词搜到 " + hit + " 首";
                if (miss > 0)
                {
                    msg += "，" + miss + " 首没找到";
                    int showN = Math.Min(2, missNames.Count);
                    if (showN > 0)
                    {
                        msg += "：" + string.Join("、", missNames.GetRange(0, showN).ToArray());
                        if (missNames.Count > showN) msg += " 等 " + missNames.Count + " 首";
                    }
                }
                ShowInfo(msg);
            }));
        }

        // 整组从列表移除（RemoveSelected 只认列表选中项，墙的菜单不能直接用）
        private void RemoveGroup(string key, List<Track> songs, bool artist)
        {
            if (songs == null || songs.Count == 0) return;
            string k = key ?? "";
            string label = string.IsNullOrEmpty(k) ? (artist ? "未知歌手" : "未知专辑") : k;
            bool hadCurrent = false;
            for (int i = 0; i < songs.Count; i++)
            {
                Track t = songs[i];
                if (t == null) continue;
                if (current == t) hadCurrent = true;
                all.Remove(t);
                view.Remove(t);
                seen.Remove(t.FilePath);
            }
            if (hadCurrent)
            {
                try { player.Stop(); }
                catch { }
                playing = false;
                wantPlay = false;
                if (current != null) current.Playing = false;
                current = null;
                UpdatePlayGlyph();
                progSlider.Value = 0;
                curTime.Text = "00:00";
                totalTime.Text = "00:00";
                ShowNoLyric();
                ShowCoverPlaceholder();
            }
            if (artist)
            {
                if (artistFilter != null && string.Equals(artistFilter, k, StringComparison.OrdinalIgnoreCase))
                    artistFilter = null;
            }
            else if (albumFilter != null && string.Equals(albumFilter, k, StringComparison.OrdinalIgnoreCase))
                albumFilter = null;                       // 正过滤着这张，删完得放开，不然列表空得没道理
            RebuildView();
            BuildWall();                                  // 墙少一块
            UpdateLibText();
            ShowInfo("已从列表移除 " + label + "（" + songs.Count + " 首）");
        }


        // ============================ 收藏 / 最近 / 索引 ============================
        private List<Track> SelectedTracks()
        {
            List<Track> sel = new List<Track>();
            if (list == null) return sel;
            foreach (object o in list.SelectedItems)
            {
                Track t = o as Track;
                if (t != null) sel.Add(t);
            }
            return sel;
        }

        // 插队：选中几首就按 view 里的先后排到队列最前面（重复的先摘掉，免得排两次）
        private void QueueNext()
        {
            List<Track> sel = SelectedTracks();
            if (sel.Count == 0) { ShowInfo("先选一首歌"); return; }

            // 按 view 的顺序取：选中的散在多处也照列表上看到的先后排
            List<Track> ordered = new List<Track>();
            for (int i = 0; i < view.Count; i++)
            {
                if (sel.Contains(view[i])) ordered.Add(view[i]);
            }
            for (int i = 0; i < sel.Count; i++)
            {
                if (!ordered.Contains(sel[i])) ordered.Add(sel[i]);   // 不在当前视图里的也别丢
            }

            for (int i = 0; i < ordered.Count; i++)
            {
                string fp = ordered[i].FilePath;
                for (int j = queue.Count - 1; j >= 0; j--)
                {
                    if (string.Equals(queue[j].FilePath, fp, StringComparison.OrdinalIgnoreCase))
                        queue.RemoveAt(j);
                }
            }
            queue.InsertRange(0, ordered);      // InsertRange 保序，多选不会插倒

            if (ordered.Count == 1) ShowInfo("已排到下一首：" + ordered[0].Title);
            else ShowInfo("已排到下一首：" + ordered.Count + " 首");
        }

        // 全选中的都收藏着 → 取消；否则（含混选）→ 全收藏
        private void ToggleFavSelected()
        {
            List<Track> sel = SelectedTracks();
            if (sel.Count == 0) { ShowInfo("先选一首歌"); return; }
            bool allFav = true;
            for (int i = 0; i < sel.Count; i++)
            {
                if (!sel[i].Fav) { allFav = false; break; }
            }
            bool target = !allFav;
            for (int i = 0; i < sel.Count; i++)
            {
                Track t = sel[i];
                t.Fav = target;
                if (target) favSet.Add(t.FilePath);
                else favSet.Remove(t.FilePath);
            }
            SaveConfig();                       // 收藏是「立刻落盘」，不等关窗
            if (favFilter) RebuildView();
            ShowInfo(target ? "已收藏 " + sel.Count + " 首" : "已取消收藏 " + sel.Count + " 首");
        }

        // 每次真正开播记一条：同一首不重复插，挪到最前
        private void RecordRecent(Track t)
        {
            if (t == null || string.IsNullOrEmpty(t.FilePath)) return;
            DateTime now = DateTime.Now;
            for (int i = recent.Count - 1; i >= 0; i--)
            {
                if (string.Equals(recent[i].Path, t.FilePath, StringComparison.OrdinalIgnoreCase)) recent.RemoveAt(i);
            }
            RecentItem ri = new RecentItem();
            ri.Time = now;
            ri.Path = t.FilePath;
            recent.Insert(0, ri);
            while (recent.Count > RecentMax) recent.RemoveAt(recent.Count - 1);

            t.RecentTicks = now.Ticks;
            t.RecentText = now.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
            if (recentFilter) RebuildView();
            SaveConfig();
        }

        // 听歌历史：每放一次插一条，不查重（同一首放十遍就是十条）
        private void RecordHistory(Track t)
        {
            if (t == null || string.IsNullOrEmpty(t.FilePath)) return;
            RecentItem h = new RecentItem();
            h.Time = DateTime.Now;
            h.Path = t.FilePath;
            history.Insert(0, h);
            while (history.Count > HistoryMax) history.RemoveAt(history.Count - 1);
            if (historyFilter) RebuildView();
            if (viewKind == VkHeat) { RedrawHeat(); SyncSideRows(); }   // 第二十轮：热力图开着就立刻跟上
        }

        // ---------- 第十九轮：这一遍听了多久 ----------
        private void BeginSession(RecentItem item)
        {
            if (item == null) { session = null; return; }
            session = new PlaySession();
            session.Item = item;
            session.RunStart = DateTime.Now;
            session.Counting = true;
        }

        // 暂停：把这一段加进累计，停表
        private void PauseSession()
        {
            if (session == null || !session.Counting) return;
            session.Accum += (DateTime.Now - session.RunStart).TotalSeconds;
            session.Counting = false;
        }

        // 继续：重新起跑
        private void ResumeSession()
        {
            if (session == null || session.Counting) return;
            session.RunStart = DateTime.Now;
            session.Counting = true;
        }

        // 结算：切歌 / 循环重播 / 退出时调；不足 0.5 秒（开了又关、打不开）就不改那条的秒数
        private void EndSession()
        {
            if (session == null) return;
            PauseSession();
            double s = session.Accum;
            if (s > MaxListenSeconds) s = MaxListenSeconds;         // 挂着睡了 8 小时也不至于记成 8 小时
            if (s >= 0.5 && session.Item != null)
                session.Item.Seconds = (int)Math.Round(s);
            session = null;
        }

        // ---------- 播放统计：数据源是 history，不读也不写任何单独的文件 ----------
        // 这条路径在库里的显示名；库里没有（文件被移走）就退回文件名
        private string StatLabel(string path)
        {
            for (int i = 0; i < all.Count; i++)
            {
                Track t = all[i];
                if (!string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase)) continue;
                string who = (t.Artist == null ? "" : t.Artist.Trim());
                string name = (t.Title == null ? "" : t.Title.Trim());
                if (name.Length == 0) name = Path.GetFileNameWithoutExtension(path);
                return who.Length > 0 ? who + " - " + name : name;
            }
            return Path.GetFileNameWithoutExtension(path);
        }

        private void ShowStats()
        {
            // 第十八轮：周 / 月 / 年次数和前 50 全从 history 算，不再读 playstats.txt
            DateTime now = DateTime.Now;
            DateTime dayStart = now.Date;
            int dow = (int)dayStart.DayOfWeek;               // 周日 = 0
            int back = dow == 0 ? 6 : dow - 1;               // 本周从周一算
            DateTime weekStart = dayStart.AddDays(-back);
            DateTime monthStart = new DateTime(now.Year, now.Month, 1);
            DateTime yearStart = new DateTime(now.Year, 1, 1);

            int wc = 0, mc = 0, yc = 0;
            DateTime latest = DateTime.MinValue;
            Dictionary<string, int> tally = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < history.Count; i++)
            {
                RecentItem h = history[i];
                if (h.Time >= weekStart) wc++;
                if (h.Time >= monthStart) mc++;
                if (h.Time >= yearStart) yc++;
                if (h.Time > latest) latest = h.Time;
                int c;
                tally.TryGetValue(h.Path, out c);
                tally[h.Path] = c + 1;
            }

            List<StatRow> rows = new List<StatRow>();
            foreach (KeyValuePair<string, int> kv in tally)
            {
                StatRow r = new StatRow();
                r.Count = kv.Value;
                r.Label = StatLabel(kv.Key);
                rows.Add(r);
            }
            rows.Sort(delegate(StatRow a, StatRow b)
            {
                int cmp = b.Count.CompareTo(a.Count);
                if (cmp != 0) return cmp;
                return string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
            });
            while (rows.Count > 50) rows.RemoveAt(rows.Count - 1);

            Window wnd = new Window();
            wnd.Title = "播放统计";
            wnd.Width = 520;
            wnd.Height = 480;
            wnd.Background = P.Bg;
            wnd.Foreground = P.Text;
            wnd.FontFamily = FontFamily;
            wnd.FontSize = 13;
            wnd.Owner = this;
            wnd.WindowStartupLocation = WindowStartupLocation.CenterOwner;

            Grid g = new Grid();
            g.Margin = new Thickness(22, 18, 22, 16);
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                       // 0 周 / 月 / 年
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });  // 1 排行
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                       // 2 脚注

            StackPanel head = new StackPanel();
            string[] tops = { "本周 " + wc + " 次", "本月 " + mc + " 次", "今年 " + yc + " 次" };
            for (int i = 0; i < tops.Length; i++)
            {
                TextBlock tl = new TextBlock();
                tl.Text = tops[i];
                tl.Foreground = i == 0 ? P.Text : P.Sub;
                tl.FontSize = i == 0 ? 15 : 13;
                tl.Margin = new Thickness(0, 0, 0, 4);
                head.Children.Add(tl);
            }
            Grid.SetRow(head, 0);
            g.Children.Add(head);

            // 表头自己画：GridView 的列头一建就去 %TEMP%\WPF 里加载光标，机器上写不了那个目录会直接抛异常
            Grid headRow = new Grid();
            headRow.Margin = new Thickness(7, 12, 8, 0);
            headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            TextBlock h1 = new TextBlock();
            h1.Text = "次数";
            h1.Foreground = P.SideSub;
            h1.FontSize = 11;
            Grid.SetColumn(h1, 0);
            headRow.Children.Add(h1);
            TextBlock h2 = new TextBlock();
            h2.Text = "歌手 - 标题";
            h2.Foreground = P.SideSub;
            h2.FontSize = 11;
            Grid.SetColumn(h2, 1);
            headRow.Children.Add(h2);
            Grid.SetRow(headRow, 1);
            headRow.VerticalAlignment = VerticalAlignment.Top;
            g.Children.Add(headRow);

            ListView lv = new ListView();
            lv.Background = P.Bg;
            lv.Foreground = P.Text;
            lv.BorderBrush = P.Border;
            lv.BorderThickness = new Thickness(1);
            lv.Margin = new Thickness(0, 36, 0, 10);
            lv.FontSize = 13;

            DataTemplate tpl = new DataTemplate();
            FrameworkElementFactory rowF = new FrameworkElementFactory(typeof(Grid));
            rowF.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 3, 6, 3));
            FrameworkElementFactory cA = new FrameworkElementFactory(typeof(System.Windows.Controls.ColumnDefinition));
            FrameworkElementFactory cB = new FrameworkElementFactory(typeof(System.Windows.Controls.ColumnDefinition));
            cA.SetValue(System.Windows.Controls.ColumnDefinition.WidthProperty, new GridLength(58));
            cB.SetValue(System.Windows.Controls.ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
            rowF.AppendChild(cA);
            rowF.AppendChild(cB);

            FrameworkElementFactory n1 = new FrameworkElementFactory(typeof(TextBlock));
            n1.SetBinding(TextBlock.TextProperty, new Binding("Count"));
            n1.SetValue(TextBlock.ForegroundProperty, P.Sub);
            n1.SetValue(Grid.ColumnProperty, 0);
            rowF.AppendChild(n1);

            FrameworkElementFactory n2 = new FrameworkElementFactory(typeof(TextBlock));
            n2.SetBinding(TextBlock.TextProperty, new Binding("Label"));
            n2.SetValue(TextBlock.ForegroundProperty, P.Text);
            n2.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            n2.SetValue(Grid.ColumnProperty, 1);
            rowF.AppendChild(n2);

            tpl.VisualTree = rowF;
            lv.ItemTemplate = tpl;

            for (int i = 0; i < rows.Count; i++) lv.Items.Add(rows[i]);
            Grid.SetRow(lv, 1);
            g.Children.Add(lv);

            TextBlock foot = new TextBlock();
            foot.Foreground = P.SideSub;
            foot.FontSize = 11;
            foot.Text = "共 " + tally.Count + " 首有记录，最近一次："
                + (history.Count > 0 ? latest.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "—");
            Grid.SetRow(foot, 2);
            g.Children.Add(foot);

            wnd.Content = g;
            wnd.Show();
        }

        // 库里新进来的歌：把 cfg 里记着的时间和收藏补回去
        private void ApplyRecentToTrack(Track t)
        {
            if (t == null || string.IsNullOrEmpty(t.FilePath)) return;
            for (int i = 0; i < recent.Count; i++)
            {
                if (!string.Equals(recent[i].Path, t.FilePath, StringComparison.OrdinalIgnoreCase)) continue;
                t.RecentTicks = recent[i].Time.Ticks;
                t.RecentText = recent[i].Time.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
                return;
            }
        }


        // ============================ 歌词复制 / 另存 ============================
        private void CopyLyric()
        {
            if (string.IsNullOrEmpty(lyricRaw)) { ShowError("这首歌还没有歌词"); return; }
            try
            {
                Clipboard.SetText(lyricRaw);
                ShowInfo("歌词已复制");
            }
            catch (Exception ex)
            {
                ShowError("复制失败：" + Brief(ex.Message));
            }
        }

        private void SaveLyricAs()
        {
            if (string.IsNullOrEmpty(lyricRaw)) { ShowError("这首歌还没有歌词"); return; }
            string name = current != null ? (current.Title ?? "") : "";
            if (current != null && !string.IsNullOrEmpty(current.Artist)) name += " - " + current.Artist;
            name = SafeFileName(name);
            if (name.Length == 0) name = "歌词";
            try
            {
                using (System.Windows.Forms.SaveFileDialog dlg = new System.Windows.Forms.SaveFileDialog())
                {
                    dlg.Title = "另存歌词";
                    dlg.Filter = "歌词文件 (*.lrc)|*.lrc|所有文件 (*.*)|*.*";
                    dlg.FileName = name + ".lrc";
                    if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                    File.WriteAllText(dlg.FileName, lyricRaw, new UTF8Encoding(false));   // 无 BOM
                    ShowInfo("歌词已保存：" + Path.GetFileName(dlg.FileName));
                }
            }
            catch (Exception ex)
            {
                ShowError("保存歌词失败：" + Brief(ex.Message));
            }
        }

        private static string SafeFileName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            char[] bad = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool ok = true;
                for (int j = 0; j < bad.Length; j++)
                {
                    if (bad[j] == c) { ok = false; break; }
                }
                sb.Append(ok ? c : '_');
            }
            return sb.ToString().Trim();
        }

        // ============================ 歌手墙的批量动作 ============================
        private void SearchArtistCovers(List<Track> songs)
        {
            if (songs == null || songs.Count == 0) return;
            StartCoverBatchForTracks(songs);
        }

        private void SearchGroupLyrics(List<Track> songs)
        {
            if (songs == null || songs.Count == 0) return;
            StartLyricBatchFor(songs);
        }

        // ============================ 左栏「播放列表…」 ============================
        // 原来顶栏那颗 ⋯ 收的就是这几项，现在挂到左栏底部
        private void ShowPlaylistMenu(FrameworkElement anchor)
        {
            ContextMenu cm = NewMenu();
            cm.Background = P.Bar;
            cm.Foreground = P.Text;
            cm.BorderBrush = P.Border;

            MenuItem miOpen = new MenuItem();
            miOpen.Header = "打开播放列表…";
            miOpen.Foreground = P.Text;
            miOpen.Click += delegate { OpenPlaylist(); };

            MenuItem miSave = new MenuItem();
            miSave.Header = "另存播放列表…";
            miSave.Foreground = P.Text;
            miSave.Click += delegate { SavePlaylist(); };

            MenuItem miStats = new MenuItem();
            miStats.Header = "播放统计…";
            miStats.Foreground = P.Text;
            miStats.Click += delegate { ShowStats(); };

            cm.Items.Add(miOpen);
            cm.Items.Add(miSave);
            cm.Items.Add(new Separator());
            cm.Items.Add(miStats);

            cm.PlacementTarget = anchor;
            cm.Placement = PlacementMode.Right;
            cm.IsOpen = true;
        }

        private void SavePlaylist()
        {
            try
            {
                using (System.Windows.Forms.SaveFileDialog dlg = new System.Windows.Forms.SaveFileDialog())
                {
                    dlg.Title = "另存播放列表";
                    dlg.Filter = "播放列表 (*.m3u)|*.m3u";
                    dlg.FileName = "播放列表.m3u";
                    if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                    int n = WritePlaylist(dlg.FileName);
                    ShowInfo("已保存 " + n + " 首到 " + Path.GetFileName(dlg.FileName));
                }
            }
            catch (Exception ex)
            {
                ShowError("保存播放列表失败：" + ex.Message);
            }
        }

        // 存的是列表里看到的顺序（含搜索过滤 / 表头排序的结果），不是库里的顺序
        private int WritePlaylist(string path)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("#EXTM3U");
            for (int i = 0; i < view.Count; i++)
            {
                Track t = view[i];
                sb.AppendLine("#EXTINF:" + (int)t.Length.TotalSeconds + "," + t.Artist + " - " + t.Title);
                sb.AppendLine(t.FilePath);
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return view.Count;
        }

        private void OpenPlaylist()
        {
            try
            {
                using (System.Windows.Forms.OpenFileDialog dlg = new System.Windows.Forms.OpenFileDialog())
                {
                    dlg.Title = "打开播放列表";
                    dlg.Filter = "播放列表 (*.m3u;*.m3u8)|*.m3u;*.m3u8";
                    dlg.Multiselect = false;
                    if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

                    int missing;
                    string baseDir = null;
                    try { baseDir = Path.GetDirectoryName(dlg.FileName); }
                    catch { baseDir = null; }
                    List<string> paths = ReadPlaylist(dlg.FileName, baseDir, out missing);

                    string note = null;
                    if (missing > 0) note = missing + " 个文件没找到，已跳过";
                    if (paths.Count == 0)
                    {
                        ShowError(note == null ? "播放列表里没有可用的音频文件" : note + "，列表里没有可用的音频文件");
                        return;
                    }
                    pendingPlaylistOrder = paths;       // 顺序等 Merge 里还原
                    playlistNote = note;
                    if (AddFiles(paths) == 0)
                    {
                        pendingPlaylistOrder = null;    // 一个都没进扫描，别留给下一次 Merge
                        playlistNote = null;
                        ShowError(note == null ? "播放列表里没有可用的音频文件" : note + "，列表里没有可用的音频文件");
                    }
                }
            }
            catch (Exception ex)
            {
                ShowError("打开播放列表失败：" + ex.Message);
            }
        }

        // 逐行读 m3u / m3u8：跳空行和 # 指令，相对路径按列表所在目录解析
        private List<string> ReadPlaylist(string path, string baseDir, out int missing)
        {
            List<string> paths = new List<string>();
            missing = 0;
            string[] lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line == null) continue;
                line = line.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                string full = line;
                try
                {
                    if (!Path.IsPathRooted(full) && !string.IsNullOrEmpty(baseDir))
                        full = Path.Combine(baseDir, full);
                    full = Path.GetFullPath(full);
                }
                catch { }
                bool ok = false;
                try { ok = File.Exists(full); }
                catch { ok = false; }
                if (!ok) { missing++; continue; }
                paths.Add(full);
            }
            return paths;
        }

        private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
        {
            DependencyObject src = e.OriginalSource as DependencyObject;
            if (src != null && FindAncestor<GridViewColumnHeader>(src) != null) return;
            Track t = list.SelectedItem as Track;
            if (t == null) return;
            // 历史里点的那首可能早被挪走了：先看一眼，别让 player.Open 抛一串英文
            if (historyFilter && !File.Exists(t.FilePath))
            {
                ShowError("文件不在了：" + t.FilePath);
                return;
            }
            PlayTrack(t);
        }

        private static T FindAncestor<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null)
            {
                T hit = d as T;
                if (hit != null) return hit;
                DependencyObject p = null;
                try { p = VisualTreeHelper.GetParent(d); }
                catch { p = null; }
                if (p == null)
                {
                    try { p = LogicalTreeHelper.GetParent(d); }
                    catch { p = null; }
                }
                d = p;
            }
            return null;
        }

        // ============================ 菜单外观 ============================
        // WPF 自带菜单是系统浅色（白底 + 左边一块图标占位），跟这套深色界面不搭，
        // 所以 ContextMenu 和 MenuItem 都自己套模板：深底、青色勾号、悬停用 P.Sel。
        private static Style darkMenuStyle;

        private static ContextMenu NewMenu()
        {
            ContextMenu cm = new ContextMenu();
            cm.Background = P.Bar;
            cm.Foreground = P.Text;
            cm.BorderBrush = P.Border;
            cm.BorderThickness = new Thickness(1);
            cm.Padding = new Thickness(0, 3, 0, 3);
            cm.Template = BuildMenuTemplate();
            if (darkMenuStyle == null) darkMenuStyle = BuildMenuItemStyle();
            cm.Resources.Add(typeof(MenuItem), darkMenuStyle);

            Style sepStyle = new Style(typeof(Separator));
            sepStyle.Setters.Add(new Setter(Separator.BackgroundProperty, P.Border));
            sepStyle.Setters.Add(new Setter(Separator.HeightProperty, 1.0));
            sepStyle.Setters.Add(new Setter(Separator.MarginProperty, new Thickness(10, 4, 10, 4)));
            cm.Resources.Add(typeof(Separator), sepStyle);
            return cm;
        }

        private static ControlTemplate BuildMenuTemplate()
        {
            FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(ContextMenu.BackgroundProperty));
            bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(ContextMenu.BorderBrushProperty));
            bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(ContextMenu.BorderThicknessProperty));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(ContextMenu.PaddingProperty));

            FrameworkElementFactory sp = new FrameworkElementFactory(typeof(StackPanel));
            sp.SetValue(StackPanel.IsItemsHostProperty, true);

            FrameworkElementFactory sv = new FrameworkElementFactory(typeof(ScrollViewer));
            sv.SetValue(ScrollViewer.CanContentScrollProperty, false);
            sv.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            sv.SetValue(FrameworkElement.MaxHeightProperty, 620.0);
            sv.AppendChild(sp);
            bd.AppendChild(sv);

            ControlTemplate t = new ControlTemplate(typeof(ContextMenu));
            t.VisualTree = bd;
            return t;
        }

        private static Style BuildMenuItemStyle()
        {
            FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "B";
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(MenuItem.BackgroundProperty));
            bd.SetValue(Border.PaddingProperty, new Thickness(0, 5, 18, 5));

            FrameworkElementFactory grid = new FrameworkElementFactory(typeof(Grid));

            FrameworkElementFactory chk = new FrameworkElementFactory(typeof(TextBlock));
            chk.Name = "CHK";
            chk.SetValue(TextBlock.TextProperty, "✓");
            chk.SetValue(TextBlock.ForegroundProperty, P.Accent);
            chk.SetValue(TextBlock.FontSizeProperty, 11.0);
            chk.SetValue(FrameworkElement.WidthProperty, 18.0);
            chk.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 0, 0, 0));
            chk.SetValue(UIElement.VisibilityProperty, Visibility.Hidden);
            grid.AppendChild(chk);

            FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.MarginProperty, new Thickness(30, 0, 0, 0));
            cp.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            cp.SetValue(System.Windows.Documents.TextElement.ForegroundProperty,
                new TemplateBindingExtension(MenuItem.ForegroundProperty));
            grid.AppendChild(cp);

            bd.AppendChild(grid);

            ControlTemplate tpl = new ControlTemplate(typeof(MenuItem));
            tpl.VisualTree = bd;

            Trigger hi = new Trigger();
            hi.Property = MenuItem.IsHighlightedProperty;
            hi.Value = true;
            hi.Setters.Add(new Setter(Border.BackgroundProperty, P.Sel, "B"));
            tpl.Triggers.Add(hi);

            Trigger ck = new Trigger();
            ck.Property = MenuItem.IsCheckedProperty;
            ck.Value = true;
            ck.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "CHK"));
            tpl.Triggers.Add(ck);

            Style st = new Style(typeof(MenuItem));
            st.Setters.Add(new Setter(MenuItem.BackgroundProperty, P.Bar));
            st.Setters.Add(new Setter(MenuItem.ForegroundProperty, P.Text));
            st.Setters.Add(new Setter(MenuItem.BorderThicknessProperty, new Thickness(0)));
            st.Setters.Add(new Setter(MenuItem.TemplateProperty, tpl));
            return st;
        }

        // ============================ 右键菜单 / 排序 ============================
        // 菜单只建一次（BuildUi 那会儿 folders 还是空的、autocover 也还没读），
        // 所以每次弹出前用 FillListMenu 按当前状态重填
        private ContextMenu BuildListMenu()
        {
            ContextMenu cm = NewMenu();
            cm.Background = P.Bar;
            cm.Foreground = P.Text;
            cm.BorderBrush = P.Border;
            FillListMenu(cm);
            return cm;
        }

        private void FillListMenu(ContextMenu cm)
        {
            if (cm == null) return;
            cm.Items.Clear();

            // 收藏：单首看那一首，多首选中的全勾着才显示「取消收藏」
            List<Track> selTracks = SelectedTracks();
            bool allFav = selTracks.Count > 0;
            for (int i = 0; i < selTracks.Count; i++)
            {
                if (!selTracks[i].Fav) { allFav = false; break; }
            }
            MenuItem miFav = new MenuItem();
            miFav.Header = allFav ? "取消收藏" : "收藏";
            miFav.Foreground = P.Text;
            miFav.IsEnabled = selTracks.Count > 0;
            miFav.Click += delegate { ToggleFavSelected(); };

            // 下一首播放：排在收藏上面，没选中就不给点
            MenuItem miQueue = new MenuItem();
            miQueue.Header = selTracks.Count > 1 ? "下一首播放（" + selTracks.Count + " 首）" : "下一首播放";
            miQueue.Foreground = P.Text;
            miQueue.IsEnabled = selTracks.Count > 0;
            miQueue.Click += delegate { QueueNext(); };

            MenuItem miRemove = new MenuItem();
            miRemove.Header = "从列表移除";
            miRemove.Foreground = P.Text;
            miRemove.Click += delegate { RemoveSelected(); };

            MenuItem miReveal = new MenuItem();
            miReveal.Header = "在资源管理器中显示";
            miReveal.Foreground = P.Text;
            miReveal.Click += delegate { RevealSelected(); };

            MenuItem miReload = new MenuItem();
            miReload.Header = "重新读取标签";
            miReload.Foreground = P.Text;
            miReload.Click += delegate { ReloadSelectedTags(); };

            MenuItem miLyric = new MenuItem();
            miLyric.Header = "搜索歌词";
            miLyric.Foreground = P.Text;
            miLyric.Click += delegate { SearchLyrics(); };

            MenuItem miInfo = new MenuItem();
            miInfo.Header = "歌曲信息";
            miInfo.Foreground = P.Text;
            miInfo.Click += delegate { ShowTrackInfo(); };

            // 歌词子菜单：复制 / 另存，都是拿面板里那份原文
            MenuItem miLyricSub = new MenuItem();
            miLyricSub.Header = "歌词";
            miLyricSub.Foreground = P.Text;
            miLyricSub.SubmenuOpened += delegate { DarkenSubmenu(miLyricSub); };

            bool hasLyric = !string.IsNullOrEmpty(lyricRaw);

            MenuItem miCopyLrc = new MenuItem();
            miCopyLrc.Header = "复制当前歌词";
            miCopyLrc.Foreground = P.Text;
            miCopyLrc.IsEnabled = hasLyric;
            miCopyLrc.Click += delegate { CopyLyric(); };

            MenuItem miSaveLrc = new MenuItem();
            miSaveLrc.Header = "另存歌词…";
            miSaveLrc.Foreground = P.Text;
            miSaveLrc.IsEnabled = hasLyric;
            miSaveLrc.Click += delegate { SaveLyricAs(); };

            miLyricSub.Items.Add(miCopyLrc);
            miLyricSub.Items.Add(miSaveLrc);

            // 桌面歌词：开关状态跟托盘那颗同步
            MenuItem miDesk = new MenuItem();
            miDesk.Header = "桌面歌词";
            miDesk.Foreground = P.Text;
            miDesk.IsCheckable = true;
            miDesk.IsChecked = deskLyricOn;
            miDesk.Click += delegate { SetDeskLyric(miDesk.IsChecked); };

            // 自动搜封面：勾掉只是不再发请求，已经躺在旁边的图照常读
            MenuItem miAutoCover = new MenuItem();
            miAutoCover.Header = "自动搜索封面";
            miAutoCover.Foreground = P.Text;
            miAutoCover.IsCheckable = true;
            miAutoCover.IsChecked = autoCover;
            miAutoCover.Click += delegate
            {
                autoCover = miAutoCover.IsChecked;
                SaveConfig();
                ShowInfo(autoCover ? "自动搜索封面：开" : "自动搜索封面：关");
            };
            miAutoCoverField = miAutoCover;      // 设置窗口改完要同步这颗（菜单每次弹出都重建，指向最新的）

            // 转换这个文件：只在单选、且文件头嗅出 MediaPlayer 不认的格式时才露头
            MenuItem miConvert = null;
            if (selTracks.Count == 1)
            {
                string cfmt = Tagger.SniffFormat(selTracks[0].FilePath);
                if (cfmt.Length > 0 && !Tagger.FormatPlayable(cfmt))
                {
                    Track ct = selTracks[0];
                    miConvert = new MenuItem();
                    miConvert.Header = "转换这个文件…（" + cfmt.ToUpperInvariant() + " → MP3）";
                    miConvert.Foreground = P.Text;
                    miConvert.Click += delegate { ConvertAndPlay(ct); };
                }
            }

            cm.Items.Add(miQueue);                     // 下一首播放
            cm.Items.Add(miFav);
            cm.Items.Add(miRemove);
            cm.Items.Add(miReveal);
            cm.Items.Add(miReload);
            cm.Items.Add(miLyric);                    // 搜索歌词（在线）
            cm.Items.Add(miLyricSub);                 // 复制 / 另存
            cm.Items.Add(miInfo);
            if (miConvert != null) cm.Items.Add(miConvert);
            cm.Items.Add(new Separator());
            cm.Items.Add(miAutoCover);
            cm.Items.Add(miDesk);
        }

        // 系统主题里子菜单那层 Border 不吃 MenuItem.Background，只能摊开之后进模板里把它刷掉
        private void DarkenSubmenu(MenuItem mi)
        {
            if (mi == null) return;
            try
            {
                mi.ApplyTemplate();
                Border bd = mi.Template.FindName("SubMenuBorder", mi) as Border;
                if (bd != null) { bd.Background = P.Bar; return; }
            }
            catch { }
            Dispatcher.BeginInvoke(new Action(delegate()
            {
                try
                {
                    Border bd = mi.Template.FindName("SubMenuBorder", mi) as Border;
                    if (bd != null) bd.Background = P.Bar;
                }
                catch { }
            }));
        }

        // 停播并把播放条归零（列表移除 / 移除文件夹共用）
        private void StopAndClear()
        {
            EndSession();                            // 停播也结算，别把时长丢了
            try { player.Stop(); }
            catch { }
            playing = false;
            wantPlay = false;
            if (current != null) current.Playing = false;
            current = null;
            UpdatePlayGlyph();
            progSlider.Value = 0;
            curTime.Text = "00:00";
            totalTime.Text = "00:00";
            ShowNoLyric();
        }

        private void OnListPreviewRightDown(object sender, MouseButtonEventArgs e)
        {
            Track t = TrackFromSource(e.OriginalSource);
            if (t == null) return;
            // 右键点在已选中的那几首里面就别改选中项，否则多选被这一下打散，「移除 3 首」没法用
            if (!list.SelectedItems.Contains(t)) list.SelectedItem = t;
        }

        private Track TrackFromSource(object source)
        {
            ListViewItem item = FindAncestor<ListViewItem>(source as DependencyObject);
            if (item == null) return null;
            return list.ItemContainerGenerator.ItemFromContainer(item) as Track;
        }

        private void RemoveSelected()
        {
            List<Track> sel = new List<Track>();
            foreach (object o in list.SelectedItems)
            {
                Track t = o as Track;
                if (t != null) sel.Add(t);
            }
            if (sel.Count == 0) return;

            if (current != null && sel.Contains(current)) StopAndClear();
            for (int i = 0; i < sel.Count; i++)
            {
                Track t = sel[i];
                all.Remove(t);
                view.Remove(t);
                seen.Remove(t.FilePath);
            }
            RebuildView();
            UpdateLibText();
            BuildWall();
            ShowInfo(sel.Count == 1 ? "已从列表移除：" + sel[0].Title : "已从列表移除 " + sel.Count + " 首");
        }

        private void RevealSelected()
        {
            Track t = list.SelectedItem as Track;
            if (t == null) return;
            RevealPath(t.FilePath);
        }

        // 资源管理器里定位一个路径；专辑菜单的「打开所在文件夹」也走这里
        private void RevealPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\"");
            }
            catch (Exception ex)
            {
                ShowError("打开资源管理器失败：" + ex.Message);
            }
        }

        private void ReloadSelectedTags()
        {
            Track t = list.SelectedItem as Track;
            if (t == null) return;
            if (!File.Exists(t.FilePath))
            {
                ShowError("文件不存在：" + t.FilePath);
                return;
            }
            Track fresh = Tagger.Build(t.FilePath);
            t.ApplyMeta(fresh.Title, fresh.Artist, fresh.Album);
            ShowInfo("已重新读取标签：" + t.Title);
        }

        // ============================ 在线歌词 ============================
        private void SearchLyrics()
        {
            Track t = list.SelectedItem as Track;
            if (t == null) return;
            string title = (t.Title == null) ? "" : t.Title.Trim();
            string artist = (t.Artist == null) ? "" : t.Artist.Trim();
            if (title.Length == 0 && artist.Length == 0)
            {
                ShowError("这首歌没有标题和歌手，没法搜歌词");
                return;
            }
            string path = t.FilePath;
            TimeSpan length = t.Length;
            bool hasLength = t.HasLength;
            string label = artist.Length > 0 ? title + " - " + artist : title;
            ShowInfo("正在搜索歌词……");

            Thread th = new Thread(delegate()
            {
                string lrc = null;
                string err = null;
                string dg = "";
                string msg = "";
                bool isErr = false;
                try
                {
                    if (!LrcSearch.FindAny(title, artist, length, hasLength, out lrc, out err, out dg)) lrc = null;
                }
                catch (Exception ex)
                {
                    err = ex.Message;
                    lrc = null;
                }

                bool saved = false;
                if (!string.IsNullOrEmpty(lrc))
                {
                    // 歌词统一存 exe 旁边的 cache\lyric\，不动音乐文件夹
                    string cacheLrc = MediaCachePath("lyric", path, ".lrc");
                    try
                    {
                        if (cacheLrc == null) throw new IOException("缓存目录建不起来");
                        File.WriteAllText(cacheLrc, lrc, new UTF8Encoding(false));
                        saved = true;
                        msg = "歌词已缓存：" + label;
                    }
                    catch (Exception ex)
                    {
                        isErr = true;
                        msg = "歌词缓存失败：" + Brief(ex.Message);
                    }
                }
                else if (!string.IsNullOrEmpty(err))
                {
                    isErr = true;
                    msg = "搜索歌词失败：" + Brief(err);
                }
                else
                {
                    msg = "没搜到「" + label + "」的歌词";
                    if (!string.IsNullOrEmpty(dg)) msg += "（" + dg + "）";
                }

                string m = msg;
                bool e2 = isErr;
                bool sv = saved;
                Dispatcher.BeginInvoke(new Action(delegate()
                {
                    if (e2) ShowError(m); else ShowInfo(m);
                    // 正好是当前播放的这首，面板立刻刷新
                    if (sv && current != null && string.Equals(current.FilePath, path, StringComparison.OrdinalIgnoreCase))
                        LoadLyrics(current);
                }));
            });
            th.IsBackground = true;
            th.Start();
        }

        private static string Brief(string s)
        {
            if (string.IsNullOrEmpty(s)) return "未知错误";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            if (s.Length > 80) s = s.Substring(0, 80) + "…";
            return s;
        }

        private void OnListPreviewDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            Track t = TrackFromSource(e.OriginalSource);
            if (t == null) return;
            dragSource = t;
            dragStart = e.GetPosition(list);
            dragArmed = true;
        }

        private void OnListPreviewUp(object sender, MouseButtonEventArgs e)
        {
            dragArmed = false;
            dragSource = null;
        }

        private void OnListMouseMove(object sender, MouseEventArgs e)
        {
            if (!dragArmed || dragSource == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { dragArmed = false; return; }
            Point p = e.GetPosition(list);
            double dx = Math.Abs(p.X - dragStart.X);
            double dy = Math.Abs(p.Y - dragStart.Y);
            if (dx < SystemParameters.MinimumHorizontalDragDistance && dy < SystemParameters.MinimumVerticalDragDistance)
                return;
            dragArmed = false;
            Track src = dragSource;
            dragSource = null;

            // 横向偏多 = 拖歌出去（FileDrop，给资源管理器 / 别的播放器）；纵向偏多 = 原来的拖拽排序
            if (src != null && dx > dy * 1.2)
            {
                string[] paths = DragOutPaths(src);
                if (paths.Length > 0)
                {
                    DataObject fd = new DataObject(DataFormats.FileDrop, paths);
                    try { DragDrop.DoDragDrop(list, fd, DragDropEffects.Copy); }
                    catch { }
                    return;                       // 这条路不改选中项、不动 view
                }
            }
            DataObject data = new DataObject("WhalePlayerTrack", src);
            try { DragDrop.DoDragDrop(list, data, DragDropEffects.Move); }
            catch { }
        }

        // 拖出去带哪些：当前选中的（多选就多个），一个没选就拿按下的那首
        private string[] DragOutPaths(Track src)
        {
            List<string> paths = new List<string>();
            foreach (object o in list.SelectedItems)
            {
                Track t = o as Track;
                if (t != null && !string.IsNullOrEmpty(t.FilePath)) paths.Add(t.FilePath);
            }
            if (paths.Count == 0 && src != null && !string.IsNullOrEmpty(src.FilePath)) paths.Add(src.FilePath);
            return paths.ToArray();
        }

        private void OnListDragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("WhalePlayerTrack"))
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
        }

        private void OnListDrop(object sender, DragEventArgs e)
        {
            Track src = e.Data.GetData("WhalePlayerTrack") as Track;
            if (src == null) return;
            Track target = TrackFromSource(e.OriginalSource);
            MoveTrack(src, target);
            e.Handled = true;
        }

        private void MoveTrack(Track src, Track target)
        {
            if (src == null) return;
            List<Track> ordered = new List<Track>(all);
            ordered.Sort(CompareOrder);
            int si = ordered.IndexOf(src);
            if (si < 0) return;
            ordered.RemoveAt(si);
            int ti = target == null ? ordered.Count : ordered.IndexOf(target);
            if (target != null && ti < 0) return;
            ordered.Insert(ti, src);
            for (int i = 0; i < ordered.Count; i++) ordered[i].Order = i;
            all.Sort(CompareOrder);
            RebuildView();
            ShowInfo("已调整顺序");
        }

        // ============================ 文件夹监视 ============================
        // 事件回调在别的线程上跑，扫盘绝不能放进去；只记时间戳，等 OnTick 里攒够 2 秒再重扫
        private void RebuildWatchers()
        {
            DisposeWatchers();
            if (!watchEnabled) return;
            List<string> roots = new List<string>(folders);
            for (int i = 0; i < roots.Count; i++)
            {
                string dir = roots[i];
                bool exists = false;
                try { exists = Directory.Exists(dir); }
                catch { exists = false; }
                if (!exists) continue;
                FileSystemWatcher w = null;
                try
                {
                    w = new FileSystemWatcher();
                    w.Path = dir;
                    w.IncludeSubdirectories = true;
                    w.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size;
                    w.Created += OnWatchChange;
                    w.Deleted += OnWatchChange;
                    w.Renamed += OnWatchChange;
                    w.EnableRaisingEvents = true;
                    watchers.Add(w);
                }
                catch
                {
                    // 目录太多 / 没权限：这个目录就当不监视，别影响别的
                    if (w != null) { try { w.Dispose(); } catch { } }
                }
            }
        }

        private void OnWatchChange(object sender, FileSystemEventArgs e)
        {
            try
            {
                dirty = true;
                dirtyAt = DateTime.Now;
            }
            catch
            {
                // 静默：回调里抛出去会直接干掉监听线程
            }
        }

        private void DisposeWatchers()
        {
            for (int i = 0; i < watchers.Count; i++)
            {
                try
                {
                    watchers[i].EnableRaisingEvents = false;
                    watchers[i].Dispose();
                }
                catch { }
            }
            watchers.Clear();
            dirty = false;
            rescanning = false;
        }

        // OnTick 里调：dirty 且距最后一次变动超过 2 秒才真的扫（复制一整张专辑时会连着抖很多下）
        private void PumpWatch()
        {
            if (!dirty || rescanning) return;
            if ((DateTime.Now - dirtyAt).TotalSeconds < 2) return;
            dirty = false;
            if (folders.Count == 0) return;
            rescanning = true;
            rescanNotify = true;
            ScanFolders(new List<string>(folders), null);
        }

        // ============================ 扫描 / 导入 ============================
        private void OpenFolder()
        {
            try
            {
                using (System.Windows.Forms.FolderBrowserDialog dlg = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dlg.Description = "选择音乐文件夹";
                    dlg.ShowNewFolderButton = false;
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                        AddFolder(dlg.SelectedPath);
                }
            }
            catch (Exception ex)
            {
                ShowError("打开文件夹对话框失败：" + ex.Message);
            }
        }

        private void AddFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            string full;
            try { full = Path.GetFullPath(path); }
            catch { return; }
            if (!Directory.Exists(full))
            {
                ShowInfo("文件夹不存在：" + full);
                return;
            }
            if (!folders.Add(full))
            {
                ShowInfo("这个文件夹已经在库里了");
                UpdateLibText();
                return;
            }
            UpdateLibText();
            RebuildWatchers();                  // 新文件夹也要被盯着
            List<string> one = new List<string>();
            one.Add(full);
            ScanFolders(one);
        }

        // 返回真正丢进扫描的条数；0 表示一个都没进来（调用方据此判断后面不会再有 Merge）
        private int AddFiles(IList<string> files)
        {
            if (files == null || files.Count == 0) return 0;
            List<string> paths = new List<string>();
            for (int i = 0; i < files.Count; i++)
            {
                string f = files[i];
                if (string.IsNullOrEmpty(f)) continue;
                if (!File.Exists(f)) continue;
                if (!Tagger.IsAudio(f))
                {
                    ShowInfo("不支持的文件类型：" + Path.GetFileName(f));
                    continue;
                }
                paths.Add(f);
            }
            if (paths.Count == 0) return 0;
            ScanFiles(paths);
            return paths.Count;
        }

        private List<string> CollectLoose(List<string> paths)
        {
            List<string> res = new List<string>();
            if (paths == null) return res;
            for (int i = 0; i < paths.Count; i++)
            {
                string p = paths[i];
                if (string.IsNullOrEmpty(p)) continue;
                bool under = false;
                foreach (string fd in folders)
                {
                    if (p.Length <= fd.Length) continue;
                    if (string.Compare(p, 0, fd, 0, fd.Length, StringComparison.OrdinalIgnoreCase) != 0) continue;
                    if (p[fd.Length] == '\\' || p[fd.Length] == '/') { under = true; break; }
                }
                if (under) continue;
                try
                {
                    if (!File.Exists(p) || !Tagger.IsAudio(p)) continue;
                }
                catch { continue; }
                res.Add(p);
            }
            return res;
        }

        private void ScanFolders(List<string> roots)
        {
            ScanFolders(roots, null);
        }

        private void ScanFolders(List<string> roots, List<string> extras)
        {
            ShowInfo("正在扫描……");
            Thread th = new Thread(delegate()
            {
                List<Track> found = new List<Track>();
                for (int i = 0; i < roots.Count; i++)
                {
                    try { Walk(roots[i], found); }
                    catch { }
                }
                if (extras != null)
                {
                    for (int i = 0; i < extras.Count; i++)
                    {
                        try { found.Add(Tagger.Build(extras[i])); }
                        catch { }
                    }
                }
                Dispatcher.BeginInvoke(new Action(delegate() { Merge(found); }));
            });
            th.IsBackground = true;
            th.Start();
        }

        private void ScanFiles(List<string> files)
        {
            ShowInfo("正在读取……");
            Thread th = new Thread(delegate()
            {
                List<Track> found = new List<Track>();
                for (int i = 0; i < files.Count; i++)
                {
                    try { found.Add(Tagger.Build(files[i])); }
                    catch { }
                }
                Dispatcher.BeginInvoke(new Action(delegate() { Merge(found); }));
            });
            th.IsBackground = true;
            th.Start();
        }

        private static void Walk(string dir, List<Track> found)
        {
            string[] files = null;
            try { files = Directory.GetFiles(dir); }
            catch { files = null; }
            if (files != null)
            {
                for (int i = 0; i < files.Length; i++)
                {
                    if (!Tagger.IsAudio(files[i])) continue;
                    try { found.Add(Tagger.Build(files[i])); }
                    catch { }
                }
            }

            string[] subs = null;
            try { subs = Directory.GetDirectories(dir); }
            catch { subs = null; }
            if (subs != null)
            {
                for (int i = 0; i < subs.Length; i++)
                {
                    try { Walk(subs[i], found); }
                    catch { }
                }
            }
        }

        private void Merge(List<Track> found)
        {
            int before = all.Count;
            int added = 0;
            for (int i = 0; i < found.Count; i++)
            {
                Track t = found[i];
                if (t == null || string.IsNullOrEmpty(t.FilePath)) continue;
                if (seen.Add(t.FilePath))
                {
                    t.Order = nextOrder++;
                    t.Fav = favSet.Contains(t.FilePath);     // cfg 里记着的收藏补回来
                    ApplyRecentToTrack(t);
                    all.Add(t);
                    added++;
                }
            }
            if (orderPending)
            {
                ApplySavedOrder();
                orderPending = false;
                nextOrder = all.Count;
                all.Sort(CompareOrder);
            }
            else if (before == 0 && all.Count > 0)
            {
                all.Sort(CompareTrack);
                for (int i = 0; i < all.Count; i++) all[i].Order = i;
                nextOrder = all.Count;
            }
            else
            {
                all.Sort(CompareOrder);
            }
            RebuildView();
            UpdateLibText();

            if (all.Count == 0) ShowInfo("没有找到可播放的音频文件（mp3 / flac / wav / m4a / aac / wma）");
            else if (added > 0) ShowInfo("已加入 " + added + " 首，共 " + all.Count + " 首");
            else ShowInfo("没有新增歌曲，共 " + all.Count + " 首");

            // 监视触发的重扫：这一轮扫完了，放开闸门；有新东西就报一句
            rescanning = false;
            if (rescanNotify)
            {
                rescanNotify = false;
                if (added > 0) ShowInfo("发现新文件，已更新列表");
            }

            // 命令行 / 拖到 exe 图标上的那首歌：入库了才放，直接放第一首
            if (pendingPlay != null)
            {
                Track want = null;
                for (int i = 0; i < all.Count; i++)
                {
                    if (string.Equals(all[i].FilePath, pendingPlay, StringComparison.OrdinalIgnoreCase))
                    {
                        want = all[i];
                        break;
                    }
                }
                if (want != null)
                {
                    pendingPlay = null;             // 找到了才清；没入库就留着，等下一次 Merge
                    PlayTrack(want);
                }
            }

            // 打开 m3u 进来的：按列表里的顺序重排 Order。走 AddFiles→ScanFiles→后台线程→Merge，
            // 到这一步才拿得到全部 Track，早一步都排不了
            if (pendingPlaylistOrder != null)
            {
                Dictionary<string, int> rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < pendingPlaylistOrder.Count; i++)
                    if (!rank.ContainsKey(pendingPlaylistOrder[i])) rank[pendingPlaylistOrder[i]] = i;
                for (int i = 0; i < all.Count; i++)
                {
                    int r;
                    if (rank.TryGetValue(all[i].FilePath, out r)) all[i].Order = r;
                    else all[i].Order = rank.Count + all[i].Order;    // 不在列表里的排后面，保持原来相对次序
                }
                all.Sort(CompareOrder);
                for (int i = 0; i < all.Count; i++) all[i].Order = i;
                nextOrder = all.Count;
                pendingPlaylistOrder = null;
                RebuildView();
            }

            if (playlistNote != null)
            {
                ShowInfo((nowText == null ? "" : nowText.Text) + " · " + playlistNote);
                playlistNote = null;
            }

            BuildWall();                           // 正看着墙时入库，跟着刷新

            // 记住上次播到哪：列表入库后，如果 lastpath 在库里就选中并定位，但不自动播放、不 Open
            if (resumeTrack == null && !string.IsNullOrEmpty(resumePath) && current == null)
            {
                for (int i = 0; i < all.Count; i++)
                {
                    if (string.Equals(all[i].FilePath, resumePath, StringComparison.OrdinalIgnoreCase))
                    {
                        resumeTrack = all[i];
                        break;
                    }
                }
                if (resumeTrack != null)
                {
                    resumePath = null;             // 只恢复一次
                    list.SelectedItem = resumeTrack;
                    list.ScrollIntoView(resumeTrack);
                    double p = resumePos > 0 ? resumePos : 0;
                    if (resumeTrack.HasLength)
                    {
                        progSlider.Maximum = resumeTrack.Length.TotalSeconds;
                        if (p > resumeTrack.Length.TotalSeconds) p = resumeTrack.Length.TotalSeconds;
                    }
                    else
                    {
                        progSlider.Maximum = Math.Max(p, 1);
                    }
                    progSlider.Value = p;
                    curTime.Text = Track.Fmt(TimeSpan.FromSeconds(p));
                    totalTime.Text = resumeTrack.HasLength ? Track.Fmt(resumeTrack.Length) : "00:00";
                    ShowInfo("上次听到 " + Track.Fmt(TimeSpan.FromSeconds(p)));
                }
            }
        }

        private void ApplySavedOrder()
        {
            if (savedOrder == null || savedOrder.Count == 0) return;
            Dictionary<string, Track> map = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < all.Count; i++) map[all[i].FilePath] = all[i];
            List<Track> ordered = new List<Track>();
            HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < savedOrder.Count; i++)
            {
                Track t;
                if (map.TryGetValue(savedOrder[i], out t) && used.Add(t.FilePath))
                    ordered.Add(t);
            }
            List<Track> rest = new List<Track>();
            for (int i = 0; i < all.Count; i++)
                if (used.Add(all[i].FilePath)) rest.Add(all[i]);
            rest.Sort(CompareTrack);
            for (int i = 0; i < rest.Count; i++) ordered.Add(rest[i]);
            for (int i = 0; i < ordered.Count; i++) ordered[i].Order = i;
        }

        // ============================ 拖放 / 键盘 ============================
        private void OnDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            try
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                string[] items = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (items == null || items.Length == 0) return;

                List<string> files = new List<string>();
                for (int i = 0; i < items.Length; i++)
                {
                    string p = items[i];
                    if (string.IsNullOrEmpty(p)) continue;
                    if (Directory.Exists(p)) AddFolder(p);
                    else if (File.Exists(p)) files.Add(p);
                }
                if (files.Count > 0) AddFiles(files);
            }
            catch (Exception ex)
            {
                ShowError("拖入失败：" + ex.Message);
            }
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F1)
            {
                ShowShortcuts();
                e.Handled = true;
                return;
            }

            if (search != null && search.IsKeyboardFocusWithin)
            {
                if (e.Key == Key.Escape)
                {
                    search.Text = "";
                    list.Focus();
                    e.Handled = true;
                }
                return;
            }

            switch (e.Key)
            {
                case Key.Space:
                    TogglePlay();
                    e.Handled = true;
                    break;
                case Key.Left:
                    SeekBy(-5);
                    e.Handled = true;
                    break;
                case Key.Right:
                    SeekBy(5);
                    e.Handled = true;
                    break;
                case Key.Up:
                    SetVolume(volSlider.Value + 5);
                    e.Handled = true;
                    break;
                case Key.Down:
                    SetVolume(volSlider.Value - 5);
                    e.Handled = true;
                    break;
                case Key.MediaPlayPause:
                    TogglePlay();
                    e.Handled = true;
                    break;
                case Key.MediaNextTrack:
                    Next(false);
                    e.Handled = true;
                    break;
                case Key.MediaPreviousTrack:
                    Prev();
                    e.Handled = true;
                    break;
            }
        }

        // ============================ 状态文字 ============================
        private void ShowInfo(string msg)
        {
            if (nowText == null) return;
            nowText.Foreground = P.Sub;
            nowText.Text = msg;
            nowText.ToolTip = string.IsNullOrEmpty(msg) ? null : msg;   // 太长了会被裁，悬停看全文
        }

        private void ShowError(string msg)
        {
            if (nowText == null) return;
            nowText.Foreground = P.Warn;
            nowText.Text = msg;
            nowText.ToolTip = string.IsNullOrEmpty(msg) ? null : msg;
        }

        private void UpdateLibText()
        {
            if (libText != null)
            {
                // 左栏那行只放统计（原来这儿是路径，路径现在挂在 ToolTip 和文件夹行上）
                string txt = all.Count + " 首 · " + AlbumCount() + " 张专辑";
                libText.Text = txt;
                libText.ToolTip = folders.Count == 0 ? null : string.Join("\n", new List<string>(folders).ToArray());
            }
            if (statText != null)
            {
                // 状态行右端：库里总数，过滤时补一个「现在显示几首」
                string s = "共 " + all.Count + " 首";
                if (view != null && view.Count != all.Count) s = "显示 " + view.Count + " / " + all.Count + " 首";
                statText.Text = s;
            }
            RefreshFolderRows();
            SyncSideRows();
        }

        // 中间省略：超过 max 个字符就把中段换成「…」，头尾各留一半（头多留一个，两侧都不少于 16 个）
        // 路径这种「前面是盘符目录、后面是目录名」的字符串，砍尾巴等于把有用的都砍掉；
        // 断点尽量落在反斜杠上，看着像 D:\DeepSeek Harness\…\music-player\testmusic
        private static string MiddleEllipsis(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return s;
            if (max < 12 || s.Length <= max) return s;
            int keep = max - 1;                       // 那个「…」占一格
            int tail = keep / 2;
            int head = keep - tail;                   // 头多留一个

            int hp = -1;
            for (int i = head; i >= 16; i--)
            {
                if (s[i] == '\\') { hp = i; break; }   // 分隔符本身留在头里
            }
            if (hp > 0) head = hp;

            int tp = -1;
            for (int i = s.Length - tail; i < s.Length; i++)
            {
                if (s[i] == '\\') { tp = i; break; }
            }
            if (tp > 0 && s.Length - tp >= 16) tail = s.Length - tp;   // 尾巴不能短于 16

            if (head + tail + 1 > max) tail = max - 1 - head;
            if (head < 3) head = 3;
            if (tail < 3) tail = 3;
            return s.Substring(0, head) + "…" + s.Substring(s.Length - tail);
        }

        // ============================ 转码（播不了的格式） ============================
        // 缓存目录：%LOCALAPPDATA%\WhalePlayer\cache\，没有就建；建不了返回 null
        private static string ConvertCacheDir()
        {
            try
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(root)) root = Path.GetTempPath();
                string dir = Path.Combine(root, "WhalePlayer");
                dir = Path.Combine(dir, "cache");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
            catch
            {
                return null;
            }
        }

        // 歌词 / 封面缓存：exe 同目录\cache\<kind>\，写不进去返回 null（别去动音乐文件夹）
        private static string MediaCacheDir(string kind)
        {
            try
            {
                string dir = Path.Combine(Path.Combine(ExeDir, "cache"), kind);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
            catch
            {
                return null;
            }
        }

        // 缓存名用「音频路径 + 大小 + 修改时间」的指纹：同名文件换了内容也分得开
        private static string MediaCachePath(string kind, string audioPath, string ext)
        {
            if (string.IsNullOrEmpty(audioPath)) return null;
            string dir = MediaCacheDir(kind);
            if (dir == null) return null;
            return Path.Combine(dir, ConvertKey(audioPath) + ext);
        }

        private static string ReadLyricCache(string audioPath)
        {
            string p = MediaCachePath("lyric", audioPath, ".lrc");
            if (p == null) return null;
            try { return File.Exists(p) ? File.ReadAllText(p, Encoding.UTF8) : null; }
            catch { return null; }
        }

        private static byte[] ReadCoverCache(string audioPath)
        {
            string p = MediaCachePath("cover", audioPath, ".jpg");
            if (p == null) return null;
            try { return File.Exists(p) ? File.ReadAllBytes(p) : null; }
            catch { return null; }
        }

        // 缓存文件名：完整路径 + 文件大小 + 最后修改时间，FNV-1a 取 8 位十六进制
        private static string ConvertKey(string path)
        {
            long size = 0;
            long ticks = 0;
            try
            {
                FileInfo fi = new FileInfo(path);
                if (fi.Exists) { size = fi.Length; ticks = fi.LastWriteTimeUtc.Ticks; }
            }
            catch
            {
            }
            string sig = path.ToLowerInvariant() + "|" +
                         size.ToString(CultureInfo.InvariantCulture) + "|" +
                         ticks.ToString(CultureInfo.InvariantCulture);
            uint h = 2166136261u;
            for (int i = 0; i < sig.Length; i++)
            {
                h ^= (uint)(sig[i] & 0xFF);
                h *= 16777619u;
            }
            return h.ToString("x8", CultureInfo.InvariantCulture) + "_" + size.ToString("x", CultureInfo.InvariantCulture);
        }

        // 缓存超过 500MB 就按最后写入时间删最旧的
        private static void TrimCache(string dir)
        {
            try
            {
                const long limit = 500L * 1024 * 1024;
                FileInfo[] fs = new DirectoryInfo(dir).GetFiles("*.mp3");
                long total = 0;
                for (int i = 0; i < fs.Length; i++) total += fs[i].Length;
                if (total <= limit) return;
                Array.Sort(fs, delegate(FileInfo a, FileInfo b)
                {
                    return a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc);
                });
                for (int i = 0; i < fs.Length && total > limit; i++)
                {
                    total -= fs[i].Length;
                    try { fs[i].Delete(); }
                    catch { }
                }
            }
            catch
            {
            }
        }

        // 拿缓存里的那份播（不改 Track.FilePath，只用一次性的 playOverride）
        private void PlayOverride(Track t, string path)
        {
            playOverride = path;
            PlayTrack(t);
        }

        // 转码并播放；全程异步，界面不卡。原文件一个字节都不碰
        private void ConvertAndPlay(Track t)
        {
            if (t == null || string.IsNullOrEmpty(t.FilePath)) return;
            string src = t.FilePath;
            if (!File.Exists(src))
            {
                ShowError("文件不在了：" + MiddleEllipsis(src, 42));
                return;
            }

            string ff = ResolveFfmpeg();
            if (ff == null)
            {
                ShowError("没找到 ffmpeg，在设置里指定一下路径");
                if (autoConvert)
                {
                    autoConvert = false;             // 没工具就别反复弹
                    SaveConfig();
                }
                return;
            }

            string dir = ConvertCacheDir();
            if (dir == null)
            {
                ShowError("建不了缓存目录，转换放弃了：" + MiddleEllipsis(src, 42));
                return;
            }

            string dst = Path.Combine(dir, ConvertKey(src) + ".mp3");
            string fmt = Tagger.SniffFormat(src);
            if (string.IsNullOrEmpty(fmt))
            {
                fmt = Path.GetExtension(src);
                if (fmt != null) fmt = fmt.TrimStart('.').ToLowerInvariant();
            }
            if (string.IsNullOrEmpty(fmt)) fmt = "未知";

            // 缓存命中：直接播
            try
            {
                if (File.Exists(dst) && new FileInfo(dst).Length > 0)
                {
                    ShowInfo("用的是转好的缓存：" + Path.GetFileName(dst));
                    PlayOverride(t, dst);
                    return;
                }
            }
            catch
            {
            }

            if (!converting.Add(src))
            {
                ShowInfo("这个文件正在转换，稍等呢");
                return;
            }

            string title = t.Title;
            string fmtUp = fmt.ToUpperInvariant();
            ShowInfo("正在转换：" + title + "（" + fmtUp + " → MP3）");

            Thread th = new Thread(delegate()
            {
                int code = -1;
                string err = "";
                try
                {
                    System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(ff);
                    psi.Arguments = "-y -v error -i \"" + src + "\" -vn -c:a libmp3lame -b:a 192k \"" + dst + "\"";
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    psi.RedirectStandardError = true;
                    using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi))
                    {
                        err = p.StandardError.ReadToEnd();       // 不读会卡在缓冲区
                        p.WaitForExit();
                        code = p.ExitCode;
                    }
                }
                catch (Exception ex)
                {
                    err = ex.Message;
                    code = -1;
                }

                bool ok = false;
                try { ok = code == 0 && File.Exists(dst) && new FileInfo(dst).Length > 0; }
                catch { ok = false; }
                string tail = LastLine(err);
                if (ok) TrimCache(dir);

                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        converting.Remove(src);
                        if (ok)
                        {
                            if (ReferenceEquals(current, t))
                            {
                                PlayOverride(t, dst);
                                ShowInfo("转换完成，开始播放");
                            }
                            else
                            {
                                ShowInfo("已转换：" + title + " → " + MiddleEllipsis(dst, 42));
                            }
                        }
                        else
                        {
                            ShowError("转换失败：" + title + "（ffmpeg 退出码 " + code + "）" +
                                      (tail.Length > 0 ? "：" + tail : ""));
                        }
                    }));
                }
                catch
                {
                }
            });
            th.IsBackground = true;
            th.Start();
        }

        // 取 stderr 最后一行非空的，报错时别把整段日志塞进状态栏
        private static string LastLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string[] ls = s.Replace("\r", "").Split('\n');
            for (int i = ls.Length - 1; i >= 0; i--)
            {
                string line = ls[i].Trim();
                if (line.Length == 0) continue;
                if (line.Length > 160) line = line.Substring(0, 160) + "…";
                return line;
            }
            return "";
        }

        // ============================ 配置 ============================
        private static string ExeDir
        {
            get
            {
                try
                {
                    string loc = Assembly.GetExecutingAssembly().Location;
                    if (!string.IsNullOrEmpty(loc)) return Path.GetDirectoryName(loc);
                }
                catch
                {
                }
                return AppDomain.CurrentDomain.BaseDirectory;
            }
        }

        private static string CfgPath
        {
            get { return Path.Combine(ExeDir, "whale.cfg"); }        }

        // 当前 exe 的完整路径（托盘图标、注册表 command 都用它）
        private static string ExePath
        {
            get
            {
                try
                {
                    string loc = Assembly.GetExecutingAssembly().Location;
                    if (!string.IsNullOrEmpty(loc)) return loc;
                }
                catch
                {
                }
                return Path.Combine(ExeDir, "WhalePlayer.exe");
            }
        }

        // 按顺序找 ffmpeg.exe，找不到返回 null；找到（或确认没有）就缓存，别每次播放都翻一遍盘
        private static string ResolveFfmpeg()
        {
            if (ffmpegProbed) return ffmpegFound;
            ffmpegProbed = true;
            string got = null;
            try
            {
                // 1 cfg 里指定的
                string cfg = null;
                MainWindow mw = Application.Current == null ? null : Application.Current.MainWindow as MainWindow;
                if (mw != null) cfg = mw.ffmpegCfg;
                if (!string.IsNullOrEmpty(cfg) && File.Exists(cfg)) got = cfg;
                // 2 exe 同目录
                if (got == null)
                {
                    string p1 = Path.Combine(ExeDir, "ffmpeg.exe");
                    if (File.Exists(p1)) got = p1;
                }
                // 3 exe 同目录 bin\
                if (got == null)
                {
                    string p2 = Path.Combine(Path.Combine(ExeDir, "bin"), "ffmpeg.exe");
                    if (File.Exists(p2)) got = p2;
                }
                // 4 环境变量 PATH 里逐个试（不调 where.exe，那个会被拦）
                if (got == null)
                {
                    string pe = Environment.GetEnvironmentVariable("PATH");
                    if (!string.IsNullOrEmpty(pe))
                    {
                        string[] dirs = pe.Split(';');
                        for (int i = 0; i < dirs.Length; i++)
                        {
                            string d = dirs[i] == null ? "" : dirs[i].Trim().Trim('"');
                            if (d.Length == 0) continue;
                            try
                            {
                                string cand = Path.Combine(d, "ffmpeg.exe");
                                if (File.Exists(cand)) { got = cand; break; }
                            }
                            catch
                            {
                                // 目录名里有非法字符就当没有
                            }
                        }
                    }
                }
            }
            catch
            {
                got = null;
            }
            ffmpegFound = got;
            return got;
        }

        // 设置里换了路径要重新找
        private static void ResetFfmpegCache()
        {
            ffmpegProbed = false;
            ffmpegFound = null;
        }

        // ============================ 音量归一化 ============================
        // 每首单独算：gain = -18 - mean，峰值再压到 -1dB 以下，夹在 [-12,+12]
        private static string GainPath
        {
            get { return Path.Combine(ExeDir, "gain.dat"); }
        }

        private void LoadGain()
        {
            if (gainLoaded) return;
            gainLoaded = true;
            gainCache.Clear();
            try
            {
                string p = GainPath;
                if (!File.Exists(p)) return;
                string[] lines = File.ReadAllLines(p, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string raw = lines[i];
                    if (raw == null) continue;
                    raw = raw.Trim();
                    if (raw.Length == 0) continue;
                    string[] parts = raw.Split('|');
                    if (parts.Length != 4) continue;
                    string fp = parts[0].Trim();
                    if (fp.Length == 0) continue;
                    long size, ticks;
                    double gain;
                    if (!long.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out size)) continue;
                    if (!long.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ticks)) continue;
                    if (!double.TryParse(parts[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out gain)) continue;
                    GainEntry e = new GainEntry();
                    e.Size = size;
                    e.Ticks = ticks;
                    e.Gain = gain;
                    gainCache[fp] = e;
                }
            }
            catch
            {
                // 缓存坏了当没有，播放按 0dB
            }
        }

        // 播放时查缓存：路径命中 + 字节数和 mtime 都对得上才用
        private double GainFor(string path)
        {
            if (string.IsNullOrEmpty(path)) return 0;
            LoadGain();
            GainEntry e;
            if (!gainCache.TryGetValue(path, out e)) return 0;
            try
            {
                FileInfo fi = new FileInfo(path);
                if (!fi.Exists) return 0;
                if (fi.Length != e.Size) return 0;
                if (fi.LastWriteTimeUtc.Ticks != e.Ticks) return 0;
            }
            catch
            {
                return 0;
            }
            return e.Gain;
        }

        private static double GainFromDb(double meanDb, double maxDb)
        {
            double gain = -18.0 - meanDb;
            double peak = -1.0 - maxDb;
            if (gain > peak) gain = peak;         // 峰值保护
            if (gain < -12.0) gain = -12.0;
            if (gain > 12.0) gain = 12.0;
            return Math.Round(gain, 1);
        }

        private static bool ParseDb(string text, string key, out double v)
        {
            v = 0;
            if (string.IsNullOrEmpty(text)) return false;
            int i = text.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return false;
            i += key.Length;
            int end = text.IndexOf("dB", i, StringComparison.OrdinalIgnoreCase);
            if (end < 0) return false;
            string num = text.Substring(i, end - i).Trim();
            return double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        // ffmpeg -af volumedetect，结果在 stderr 里
        private static bool VolDetect(string ff, string file, out double meanDb, out double maxDb)
        {
            meanDb = 0;
            maxDb = 0;
            string err = "";
            try
            {
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(ff);
                psi.Arguments = "-hide_banner -nostats -i \"" + file + "\" -af volumedetect -f null NUL";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardError = true;
                psi.RedirectStandardOutput = true;
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi))
                {
                    err = p.StandardError.ReadToEnd();       // 不读会卡在缓冲区
                    p.WaitForExit();
                }
            }
            catch
            {
                return false;
            }
            double mean, max;
            if (!ParseDb(err, "mean_volume:", out mean)) return false;
            if (!ParseDb(err, "max_volume:", out max)) return false;
            meanDb = mean;
            maxDb = max;
            return true;
        }

        private void ScanGains()
        {
            if (gainScanning) return;
            string ff = ResolveFfmpeg();
            if (ff == null)
            {
                ShowError("没找到 ffmpeg，在设置里指定一下路径");
                return;
            }
            List<Track> work = new List<Track>(all);
            if (work.Count == 0)
            {
                ShowInfo("库里还没有歌，先加几首吧");
                return;
            }
            if (MessageBox.Show("要扫 " + work.Count + " 首，可能几十秒", "扫描音量",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

            gainScanning = true;
            if (gainScanBtn != null) gainScanBtn.IsEnabled = false;
            ShowInfo("扫描音量 0/" + work.Count);

            string ffPath = ff;
            Thread th = new Thread(delegate()
            {
                Dictionary<string, GainEntry> found = new Dictionary<string, GainEntry>(StringComparer.OrdinalIgnoreCase);
                int total = work.Count;
                int skip = 0;
                for (int i = 0; i < total; i++)
                {
                    Track t = work[i];
                    string fp = t == null ? null : t.FilePath;
                    if (!string.IsNullOrEmpty(fp) && !found.ContainsKey(fp))
                    {
                        double mean, max;
                        if (VolDetect(ffPath, fp, out mean, out max))
                        {
                            try
                            {
                                FileInfo fi = new FileInfo(fp);
                                GainEntry e = new GainEntry();
                                e.Size = fi.Length;
                                e.Ticks = fi.LastWriteTimeUtc.Ticks;
                                e.Gain = GainFromDb(mean, max);
                                found[fp] = e;
                            }
                            catch
                            {
                                skip++;
                            }
                        }
                        else
                        {
                            skip++;
                        }
                    }
                    int done = i + 1;
                    string msg = "扫描音量 " + done + "/" + total;
                    try
                    {
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            ShowInfo(msg);
                        }));
                    }
                    catch
                    {
                    }
                }

                int ok = found.Count;
                string err = null;
                if (ok > 0)
                {
                    try
                    {
                        StringBuilder sb = new StringBuilder();
                        foreach (KeyValuePair<string, GainEntry> kv in found)
                        {
                            sb.AppendLine(kv.Key + "|" + kv.Value.Size.ToString(CultureInfo.InvariantCulture)
                                + "|" + kv.Value.Ticks.ToString(CultureInfo.InvariantCulture)
                                + "|" + kv.Value.Gain.ToString("0.0", CultureInfo.InvariantCulture));
                        }
                        File.WriteAllText(GainPath, sb.ToString(), new UTF8Encoding(false));
                    }
                    catch (Exception ex)
                    {
                        err = ex.Message;
                    }
                }

                try
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        gainScanning = false;
                        if (gainScanBtn != null) gainScanBtn.IsEnabled = true;
                        if (ok == 0)
                        {
                            ShowError("一首都没抓到音量，gain.dat 没写");
                        }
                        else if (err != null)
                        {
                            ShowError("gain.dat 写不进去：" + err);
                        }
                        else
                        {
                            // 只把这次扫到的替换进缓存，没扫到的（被跳过的）保持原样
                            LoadGain();
                            foreach (KeyValuePair<string, GainEntry> kv in found) gainCache[kv.Key] = kv.Value;
                            ShowInfo("增益已更新：" + ok + " 首，跳过 " + skip + " 首");
                        }
                    }));
                }
                catch
                {
                }
            });
            th.IsBackground = true;
            th.Start();
        }

        // 桌面歌词窗很矮（40 来像素），IsOnScreen 里那个 100 的下限会把正常位置也判成越界，
        // 所以先垫到 100 再看：只要那个矩形跟虚拟屏幕有交叠就算还没跑出去
        private static bool IsDeskPosOk(double l, double t, double w, double h)
        {
            if (w < 100) w = 100;
            if (h < 100) h = 100;
            return IsOnScreen(l, t, w, h);
        }

        private static bool IsOnScreen(double l, double t, double w, double h)
        {
            if (w < 100 || h < 100) return false;
            double vl = SystemParameters.VirtualScreenLeft;
            double vt = SystemParameters.VirtualScreenTop;
            double vw = SystemParameters.VirtualScreenWidth;
            double vh = SystemParameters.VirtualScreenHeight;
            return l < vl + vw && l + w > vl && t < vt + vh && t + h > vt;
        }

        private string WindowPosString()
        {
            double l = Left, t = Top, w = Width, h = Height;
            if (mini) h = restoreHeight;   // 迷你时存还原高度，别把迷你高度写进 win
            if (WindowState != WindowState.Normal)
            {
                Rect r = RestoreBounds;
                if (r.Width > 0 && r.Height > 0) { l = r.Left; t = r.Top; w = r.Width; h = r.Height; }
            }
            return ((int)Math.Round(l)).ToString(CultureInfo.InvariantCulture) + "," +
                   ((int)Math.Round(t)).ToString(CultureInfo.InvariantCulture) + "," +
                   ((int)Math.Round(w)).ToString(CultureInfo.InvariantCulture) + "," +
                   ((int)Math.Round(h)).ToString(CultureInfo.InvariantCulture);
        }

        private void LoadConfig()
        {
            try
            {
                string path = CfgPath;
                if (!File.Exists(path)) return;
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string raw = lines[i];
                    if (raw == null) continue;
                    raw = raw.Trim();
                    if (raw.Length == 0) continue;
                    if (raw[0] == '#') continue;
                    int eq = raw.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = raw.Substring(0, eq).Trim().ToLowerInvariant();
                    string val = raw.Substring(eq + 1).Trim();

                    if (key == "volume")
                    {
                        double d;
                        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                        {
                            if (d < 0) d = 0;
                            if (d > 1) d = 1;
                            volSlider.Value = d * 100.0;
                        }
                    }
                    else if (key == "mode")
                    {
                        int m;
                        if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out m) && m >= 0 && m <= 3)
                            mode = m;
                    }
                    else if (key == "tray")
                    {
                        int tv;
                        if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out tv))
                            trayEnabled = (tv != 0);
                    }
                    else if (key == "autocover")
                    {
                        int cv;
                        if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out cv))
                            autoCover = (cv != 0);
                    }
                    else if (key == "desklyric")
                    {
                        int dv;
                        if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out dv))
                            deskLyricOn = (dv != 0);
                    }
                    else if (key == "deskfont")
                    {
                        double df;
                        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out df))
                        {
                            if (df < 14) df = 14;
                            if (df > 64) df = 64;
                            deskFont = df;
                        }
                    }
                    else if (key == "deskpos")
                    {
                        string[] parts = val.Split(',');
                        if (parts.Length == 2)
                        {
                            double dl, dt;
                            if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out dl) &&
                                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out dt))
                            {
                                // 宽高按当前窗量，没建窗就按老尺寸 640×76
                                double dw = (deskWin != null && deskWin.ActualWidth > 0) ? deskWin.ActualWidth : 640;
                                double dh = (deskWin != null && deskWin.ActualHeight > 0) ? deskWin.ActualHeight : 76;
                                if (IsDeskPosOk(dl, dt, dw, dh))
                                {
                                    deskPosL = dl;
                                    deskPosT = dt;
                                    deskPosSet = true;
                                }
                            }
                        }
                    }
                    else if (key == "watch")
                    {
                        int wv;
                        if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out wv))
                            watchEnabled = (wv != 0);
                    }
                    else if (key == "autoconvert")
                    {
                        int acv;
                        if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out acv))
                            autoConvert = (acv != 0);
                    }
                    else if (key == "ffmpeg")
                    {
                        ffmpegCfg = val;               // 用户指定的 ffmpeg.exe；空的就按默认顺序找
                    }
                    else if (key == "normalize")
                    {
                        int nv;
                        if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out nv))
                            normalizeOn = (nv != 0);
                    }
                    else if (key == "hotkeys")
                    {
                        int hv2;
                        if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out hv2))
                            hotkeysOn = (hv2 != 0);        // 旧 cfg 没这行就按默认 1
                    }
                    else if (key == "speed")
                    {
                        double sp;
                        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out sp))
                        {
                            if (sp < 0.5) sp = 0.5;
                            if (sp > 2.0) sp = 2.0;
                            speed = sp;
                            if (speedBtn != null) speedBtn.Content = SpeedText(sp);
                            try { player.SpeedRatio = sp; }
                            catch { }
                        }
                    }
                    else if (key == "lyricw")
                    {
                        double lw;
                        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out lw))
                        {
                            if (lw < 180) lw = 180;
                            if (lw > 520) lw = 520;
                            lyricWidth = lw;
                            if (lyricPanel != null) lyricPanel.Width = lw;
                        }
                    }
                    else if (key == "mini")
                    {
                        int mv;
                        if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out mv))
                            mini = (mv != 0);
                    }
                    else if (key == "mini_h")
                    {
                        double mh;
                        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out mh) && mh > 100)
                            restoreHeight = mh;
                    }
                    else if (key == "lastpath")
                    {
                        resumePath = val.Length > 0 ? val : null;
                    }
                    else if (key == "lastpos")
                    {
                        double lp;
                        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out lp) && lp > 0)
                            resumePos = lp;
                    }
                    else if (key == "colw")
                    {
                        string[] parts = val.Split(',');
                        if (parts.Length >= 4)
                        {
                            double[] ws = new double[5];
                            ws[4] = 34;
                            bool ok = true;
                            for (int ci = 0; ci < parts.Length && ci < 5; ci++)
                            {
                                if (!double.TryParse(parts[ci], NumberStyles.Float, CultureInfo.InvariantCulture, out ws[ci]) || ws[ci] < 20)
                                {
                                    ok = false;
                                    break;
                                }
                            }
                            if (ok)
                            {
                                colWidths = ws;
                                colCustom = true;
                            }
                        }
                    }
                    else if (key == "fav")
                    {
                        if (val.Length > 0) favSet.Add(val);       // 一行一首，可以很多行
                    }
                    else if (key == "recent")
                    {
                        int bar = val.IndexOf('|');                 // 时间戳|路径
                        if (bar > 0)
                        {
                            DateTime tm;
                            string ts = val.Substring(0, bar).Trim();
                            string rp = val.Substring(bar + 1).Trim();
                            if (rp.Length > 0 && DateTime.TryParseExact(ts, "yyyy-MM-dd HH:mm",
                                    CultureInfo.InvariantCulture, DateTimeStyles.None, out tm))
                            {
                                RecentItem ri = new RecentItem();
                                ri.Time = tm;
                                ri.Path = rp;
                                recent.Add(ri);
                            }
                        }
                    }
                    else if (key == "hist")
                    {
                        // 听歌历史：时间戳|路径[|秒数]。路径里本身可能带 |，所以秒数按**最后一个** | 认：
                        //   两段              → 秒数 -1（旧 cfg，不知道听了多久）
                        //   三段且末段是整数  → 用那个数（小于 0 规整成 -1）
                        //   末段不是纯数字    → 整串当路径，秒数 -1
                        int bar = val.IndexOf('|');
                        if (bar > 0)
                        {
                            DateTime tm;
                            string ts = val.Substring(0, bar).Trim();
                            string rest = val.Substring(bar + 1);
                            int seconds = -1;
                            int lastBar = rest.LastIndexOf('|');
                            if (lastBar > 0)
                            {
                                string tail = rest.Substring(lastBar + 1).Trim();
                                int sec;
                                if (tail.Length > 0 &&
                                    int.TryParse(tail, NumberStyles.Integer, CultureInfo.InvariantCulture, out sec))
                                {
                                    seconds = sec < 0 ? -1 : sec;
                                    rest = rest.Substring(0, lastBar);
                                }
                            }
                            string hp = rest.Trim();
                            if (hp.Length > 0 && DateTime.TryParseExact(ts, "yyyy-MM-dd HH:mm:ss",
                                    CultureInfo.InvariantCulture, DateTimeStyles.None, out tm))
                            {
                                RecentItem hi2 = new RecentItem();
                                hi2.Time = tm;
                                hi2.Path = hp;
                                hi2.Seconds = seconds;
                                history.Add(hi2);
                            }
                        }
                    }
                    else if (key == "folder")
                    {
                        if (val.Length > 0 && Directory.Exists(val))
                        {
                            try { folders.Add(Path.GetFullPath(val)); }
                            catch { }
                        }
                    }
                    else if (key == "win")
                    {
                        string[] parts = val.Split(',');
                        if (parts.Length == 4)
                        {
                            double l, t, w, h;
                            if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out l) &&
                                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out t) &&
                                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out w) &&
                                double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out h))
                            {
                                if (IsOnScreen(l, t, w, h))
                                {
                                    Left = l;
                                    Top = t;
                                    Width = w;
                                    Height = h;
                                    WindowStartupLocation = WindowStartupLocation.Manual;
                                }
                            }
                        }
                    }
                    else if (key == "order")
                    {
                        if (val.Length > 0)
                        {
                            if (savedOrder == null) savedOrder = new List<string>();
                            savedOrder.Add(val);
                        }
                    }
                }
                orderPending = savedOrder != null && savedOrder.Count > 0;

                // 最近播放：按时间倒排、截断到 200 条（cfg 里可能攒得比这多）
                if (recent.Count > 0)
                {
                    recent.Sort(delegate(RecentItem a, RecentItem b) { return b.Time.CompareTo(a.Time); });
                    while (recent.Count > RecentMax) recent.RemoveAt(recent.Count - 1);
                }

                // 听歌历史：同样倒排、截断到 300 条；旧 cfg 没有 hist= 就还是空历史
                if (history.Count > 0)
                {
                    history.Sort(delegate(RecentItem a, RecentItem b) { return b.Time.CompareTo(a.Time); });
                    while (history.Count > HistoryMax) history.RemoveAt(history.Count - 1);
                }
            }
            catch
            {
                // 配置坏了就当没有
            }
        }

        private void SaveConfig()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("volume=" + (volSlider.Value / 100.0).ToString("0.00", CultureInfo.InvariantCulture));
                sb.AppendLine("mode=" + mode.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("tray=" + (trayEnabled ? "1" : "0"));
                sb.AppendLine("autocover=" + (autoCover ? "1" : "0"));
                sb.AppendLine("watch=" + (watchEnabled ? "1" : "0"));
                sb.AppendLine("desklyric=" + (deskLyricOn ? "1" : "0"));
                sb.AppendLine("deskfont=" + ((int)Math.Round(deskFont)).ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("deskpos=" + (deskPosSet
                    ? ((int)Math.Round(deskPosL)).ToString(CultureInfo.InvariantCulture) + "," +
                      ((int)Math.Round(deskPosT)).ToString(CultureInfo.InvariantCulture)
                    : ""));
                sb.AppendLine("autoconvert=" + (autoConvert ? "1" : "0"));
                sb.AppendLine("ffmpeg=" + (ffmpegCfg == null ? "" : ffmpegCfg));
                sb.AppendLine("normalize=" + (normalizeOn ? "1" : "0"));
                sb.AppendLine("hotkeys=" + (hotkeysOn ? "1" : "0"));
                sb.AppendLine("speed=" + speed.ToString("0.0#", CultureInfo.InvariantCulture));
                sb.AppendLine("lyricw=" + ((int)Math.Round(lyricWidth)).ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("mini=" + (mini ? "1" : "0"));
                sb.AppendLine("mini_h=" + ((int)Math.Round(mini ? restoreHeight : Height)).ToString(CultureInfo.InvariantCulture));
                string lastPath = "";
                string lastPos = "0";
                if (current != null && !string.IsNullOrEmpty(current.FilePath))
                {
                    lastPath = current.FilePath;
                    double p = 0;
                    try { if (player.NaturalDuration.HasTimeSpan) p = player.Position.TotalSeconds; }
                    catch { }
                    if (p < 0) p = 0;
                    lastPos = p.ToString("0.0", CultureInfo.InvariantCulture);
                }
                sb.AppendLine("lastpath=" + lastPath);
                sb.AppendLine("lastpos=" + lastPos);
                if (colCustom && HasColMemory())
                {
                    sb.AppendLine("colw=" + ((int)Math.Round(colWidths[0])).ToString(CultureInfo.InvariantCulture) + "," +
                        ((int)Math.Round(colWidths[1])).ToString(CultureInfo.InvariantCulture) + "," +
                        ((int)Math.Round(colWidths[2])).ToString(CultureInfo.InvariantCulture) + "," +
                        ((int)Math.Round(colWidths[3])).ToString(CultureInfo.InvariantCulture) + "," +
                        ((int)Math.Round(colWidths[4] < 20 ? 34 : colWidths[4])).ToString(CultureInfo.InvariantCulture));
                }
                sb.AppendLine("win=" + WindowPosString());
                List<Track> ord = new List<Track>(all);
                ord.Sort(CompareOrder);
                foreach (Track t in ord) sb.AppendLine("order=" + t.FilePath);
                foreach (string fp in favSet) sb.AppendLine("fav=" + fp);
                for (int ri = 0; ri < recent.Count; ri++)
                {
                    sb.AppendLine("recent=" + recent[ri].Time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                                  + "|" + recent[ri].Path);
                }
                for (int hi = 0; hi < history.Count; hi++)
                {
                    // 秒数不知道也照写 |-1，三种形状统一由 LoadConfig 那边认
                    sb.AppendLine("hist=" + history[hi].Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                                  + "|" + history[hi].Path
                                  + "|" + history[hi].Seconds.ToString(CultureInfo.InvariantCulture));
                }
                foreach (string f in folders) sb.AppendLine("folder=" + f);
                File.WriteAllText(CfgPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch
            {
                // 写不进去也不能崩
            }
        }
    }
}

