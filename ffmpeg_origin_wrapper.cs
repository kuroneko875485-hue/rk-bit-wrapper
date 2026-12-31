// LR / radiko origin ラッパー（RadiKool 向け・ffmpeg / ffplay 兼用）
//
// RadiKool が呼ぶ ffmpeg.exe（録音）/ ffplay.exe（再生）になりすまし、
// 以下の書き換えとヘッダー挿入を行い、本物の実行ファイルへ丸投げする。
//
// 1. 入力URLが LR のとき：旧ホスト (mtist.as.smartstream.ne.jp / http) を
//    新ホスト (lrst.smartstream.ne.jp / https) へ書き換え（2026-12-19頃の配信URL変更対応）、
//    Origin / Referer ヘッダーを挿入する。
// 2. 入力URLが radiko (f-radiko.smartstream.ne.jp) のとき：
//    alliance-stream の m3u8 プレイリスト URL に自動変換する。
//
//   ffmpeg.exe  → 本物 ffmpeg.origin.exe を呼ぶ（-i の前に -headers を挿入）
//   ffplay.exe  → 本物 ffplay.origin.exe を呼ぶ（位置引数URL の前に -headers を挿入）
//
// 本物の名前は「自分自身のファイル名 + .origin.exe」で自動決定する。
// そのため、ビルドした 1 つの exe を ffmpeg.exe / ffplay.exe の両方にコピーするだけで両対応できる。
//
// NHK など対象ホスト以外の引数は一切変更せず素通しする。
// 既に -headers が付いている場合は、その値に Origin / Referer を足す（既にある場合は足さない）。
//
// 環境変数 RK_WRAPPER_LOG=1 を付けると、書き換え前後の引数を exe と同じフォルダの
// rk-wrapper.log に追記する（うまくいかない環境の切り分け用）。
// 既定（未設定、または 0 など 1 以外）ではログは出ない。
// 標準入出力と終了コードは完全に透過するので、RadiKool の録音停止（stdin への 'q'）もそのまま届く。
//
// 【停止の確実化】RadiKool は再生停止時にこのラッパー(ffplay.exe)を強制終了(Kill)するが、
// その際に子プロセス(本物 ffplay.origin.exe)が孤児として残り再生し続ける問題があるため、
// 子プロセスを「kill-on-close」のジョブオブジェクトに入れる。これにより、ラッパーが
// （Kill を含め）どんな理由で終了しても、OS が確実に子プロセスを終了させる。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Text.RegularExpressions;

internal static class RkBitWrapper
{
    // LR の配信CDNホスト（旧 → 新。2026-12-19頃に旧ホストは 404 になった）
    private const string OldHost = "mtist.as.smartstream.ne.jp";
    private const string NewHost = "lrst.smartstream.ne.jp";

    // radiko の alliance 配信タイプ。既定は通常版の "b"。
    // エリアフリー契約をしていて使う場合だけ "c" に変更する。ビルド前にここだけ変更する。
    private const string RadikoType = "b";
    private const string RadikoHost = "f-radiko.smartstream.ne.jp";

    // 挿入するヘッダー（末尾 CRLF はヘッダー行の終端）
    private const string OriginHeaderValue =
        "Origin: https://listenradio.jp\r\nReferer: https://listenradio.jp/\r\n";

    // ジョブオブジェクトのハンドル（プロセス終了まで開いたまま保持する）
    private static IntPtr _jobHandle = IntPtr.Zero;

    private static int Main(string[] args)
    {
        string exeDir = AppDomain.CurrentDomain.BaseDirectory;

        // 本物の実行ファイル名 = 自分自身の名前 + ".origin.exe"
        //   ffmpeg.exe → ffmpeg.origin.exe / ffplay.exe → ffplay.origin.exe
        string selfBase;
        try
        {
            selfBase = Path.GetFileNameWithoutExtension(
                Process.GetCurrentProcess().MainModule.FileName);
        }
        catch
        {
            selfBase = "ffmpeg";
        }
        string realName = selfBase + ".origin.exe";
        string realPath = Path.Combine(exeDir, realName);

        if (!File.Exists(realPath))
        {
            Console.Error.WriteLine(
                "[rk-bit-wrapper] 本物の実行ファイルが見つかりません: " + realPath);
            return 2;
        }

        string[] originalArgs = (string[])args.Clone();
        string[] finalArgs = BuildArgs(args);
        LogDebug(exeDir, selfBase, originalArgs, finalArgs);
        string commandLine = ArgvToCommandLine(finalArgs);

        var psi = new ProcessStartInfo
        {
            FileName = realPath,
            Arguments = commandLine,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Directory.GetCurrentDirectory(),
        };

        using (var child = new Process { StartInfo = psi })
        {
            try
            {
                child.Start();
            }
            catch (Exception ex)
            {
                // 本物が壊れている・実行形式が合わない等。原因が分かる形で出す。
                Console.Error.WriteLine(
                    "[rk-bit-wrapper] 本物の実行ファイルを起動できません: " + realPath);
                Console.Error.WriteLine("[rk-bit-wrapper] " + ex.Message);
                return 3;
            }

            // 親(このラッパー)が終了したら子(本物)も必ず終了させる。
            // RadiKool が停止ボタンでラッパーを Kill しても、子の再生/録音が残らないようにする。
            AssignToKillOnCloseJob(child);

            // 親(RadiKool) stdin -> 子 stdin（'q' による停止などを透過）
            var stdinThread = new Thread(() => PumpStdin(child)) { IsBackground = true };
            // 子 stdout/stderr -> 親（RadiKool がログ・進捗を読む）
            var stdoutThread = new Thread(() => PumpOut(child.StandardOutput.BaseStream,
                Console.OpenStandardOutput())) { IsBackground = true };
            var stderrThread = new Thread(() => PumpOut(child.StandardError.BaseStream,
                Console.OpenStandardError())) { IsBackground = true };

            stdinThread.Start();
            stdoutThread.Start();
            stderrThread.Start();

            child.WaitForExit();

            // 出力の取りこぼしを防ぐため、出力ポンプの終了を少し待つ
            stdoutThread.Join(2000);
            stderrThread.Join(2000);

            return child.ExitCode;
        }
    }

    // 必要なときだけ Origin ヘッダーを挿入した引数列を返す。
    //   ffmpeg: 「-i」の前に挿入。  ffplay: 入力URL（位置引数）の前に挿入。
    private static string[] BuildArgs(string[] args)
    {
        int iIndex = -1;
        int hostIndex = -1;
        int headersIndex = -1;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].IndexOf(RadikoHost, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                string stationId = ExtractStationId(args[i]);
                if (stationId != null)
                {
                    args[i] = "https://alliance-stream-radiko.smartstream.ne.jp/so/playlist.m3u8?station_id="
                        + stationId + "&l=195&type=" + RadikoType + "&lsid=alliance&noad=1";
                }
                // 局IDが取れない形なら書き換えず素通しする（落とさない）。
            }
            // LR 旧URL（http://mtist...）を新URL（https://lrst...）へ書き換える（大文字小文字不問）
            if (args[i].IndexOf(OldHost, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                args[i] = Regex.Replace(args[i],
                    "(?i)https?://" + Regex.Escape(OldHost), "https://" + NewHost);
                args[i] = Regex.Replace(args[i],
                    "(?i)" + Regex.Escape(OldHost), NewHost);
            }
            if (headersIndex < 0 && args[i] == "-headers")
            {
                headersIndex = i;
            }
            if (iIndex < 0 && args[i] == "-i")
            {
                iIndex = i;
            }
            if (hostIndex < 0 &&
                args[i].IndexOf(NewHost, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                hostIndex = i;
            }
        }

        // 対象ホストを含まなければ素通し
        if (hostIndex < 0)
        {
            return args;
        }

        // 既に -headers がある場合は、その値に Origin / Referer を足す
        if (headersIndex >= 0)
        {
            int valueIndex = headersIndex + 1;
            if (valueIndex < args.Length &&
                args[valueIndex].IndexOf("Origin:", StringComparison.OrdinalIgnoreCase) < 0)
            {
                string v = args[valueIndex];
                if (v.Length > 0 && !v.EndsWith("\n"))
                {
                    v += "\r\n";
                }
                args[valueIndex] = v + OriginHeaderValue;
            }
            return args;
        }

        // 挿入位置: -i があれば -i の前（ffmpeg）、無ければ入力URLの前（ffplay の位置引数）
        int insertPos = (iIndex >= 0) ? iIndex : hostIndex;

        var result = new List<string>(args.Length + 2);
        for (int i = 0; i < insertPos; i++)
        {
            result.Add(args[i]);
        }
        result.Add("-headers");
        result.Add(OriginHeaderValue);
        for (int i = insertPos; i < args.Length; i++)
        {
            result.Add(args[i]);
        }
        return result.ToArray();
    }

    // radiko URL から局IDを取り出す。想定と違う形なら null（書き換えない）。
    // 想定: https://f-radiko.smartstream.ne.jp/<局ID>/...
    private static string ExtractStationId(string url)
    {
        Uri uri;
        if (!Uri.TryCreate(url, UriKind.Absolute, out uri))
        {
            return null;
        }
        if (!string.Equals(uri.Host, RadikoHost, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        string[] segments = uri.AbsolutePath.Split(
            new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return null;
        }
        string stationId = Uri.UnescapeDataString(segments[0]);
        if (stationId.Length == 0)
        {
            return null;
        }
        for (int i = 0; i < stationId.Length; i++)
        {
            char c = stationId[i];
            bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')
                || (c >= '0' && c <= '9') || c == '-' || c == '_';
            if (!ok)
            {
                return null;
            }
        }
        return stationId;
    }

    // 環境変数 RK_WRAPPER_LOG=1 のときだけ、書き換え前後の引数をログに残す。
    private static void LogDebug(string exeDir, string selfBase,
        string[] originalArgs, string[] finalArgs)
    {
        try
        {
            if (Environment.GetEnvironmentVariable("RK_WRAPPER_LOG") != "1")
            {
                return;
            }
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                + " [" + selfBase + "]\r\n"
                + "  before: " + ArgvToCommandLine(originalArgs) + "\r\n"
                + "  after : " + ArgvToCommandLine(finalArgs) + "\r\n";
            File.AppendAllText(Path.Combine(exeDir, "rk-wrapper.log"),
                line, Encoding.UTF8);
        }
        catch
        {
            // ログが書けなくても通常動作は継続する。
        }
    }

    // 子プロセスを kill-on-close のジョブに入れる。
    // このラッパーが終了（Kill 含む）すると OS がジョブを閉じ、子プロセスも終了する。
    private static void AssignToKillOnCloseJob(Process child)
    {
        try
        {
            IntPtr hJob = CreateJobObject(IntPtr.Zero, null);
            if (hJob == IntPtr.Zero)
            {
                return;
            }

            var ext = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            ext.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;

            int len = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr p = Marshal.AllocHGlobal(len);
            try
            {
                Marshal.StructureToPtr(ext, p, false);
                SetInformationJobObject(hJob, JobObjectExtendedLimitInformation, p, (uint)len);
            }
            finally
            {
                Marshal.FreeHGlobal(p);
            }

            AssignProcessToJobObject(hJob, child.Handle);

            // hJob は意図的に閉じない。プロセス終了時に OS が閉じ、kill-on-close が発動する。
            _jobHandle = hJob;
        }
        catch
        {
            // ジョブが使えない環境でも通常動作は継続する（停止伝播のみ効かない）。
        }
    }

    // 親 stdin を子 stdin へ中継。親側が EOF になったら子 stdin を閉じる。
    private static void PumpStdin(Process child)
    {
        try
        {
            using (Stream input = Console.OpenStandardInput())
            using (Stream childIn = child.StandardInput.BaseStream)
            {
                var buf = new byte[4096];
                int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    childIn.Write(buf, 0, n);
                    childIn.Flush();
                }
            }
        }
        catch
        {
            // 親が stdin を渡さない/閉じた場合などは無視
        }
    }

    // 子の出力ストリームを親の出力へ逐次中継（フラッシュしながら）。
    private static void PumpOut(Stream from, Stream to)
    {
        try
        {
            var buf = new byte[4096];
            int n;
            while ((n = from.Read(buf, 0, buf.Length)) > 0)
            {
                to.Write(buf, 0, n);
                to.Flush();
            }
        }
        catch
        {
            // 中継先が閉じられた場合などは無視
        }
    }

    // 引数配列を Windows のコマンドライン文字列へ正しくクオートして連結する
    // （CommandLineToArgvW の規則に対応）。
    private static string ArgvToCommandLine(string[] args)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < args.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }
            AppendQuoted(sb, args[i]);
        }
        return sb.ToString();
    }

    private static void AppendQuoted(StringBuilder sb, string arg)
    {
        // 空白・タブ・クオートを含まなければそのまま
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0)
        {
            sb.Append(arg);
            return;
        }

        sb.Append('"');
        for (int i = 0; ; i++)
        {
            int backslashes = 0;
            while (i < arg.Length && arg[i] == '\\')
            {
                i++;
                backslashes++;
            }

            if (i == arg.Length)
            {
                // 末尾のバックスラッシュは閉じクオート前で 2 倍にする
                sb.Append('\\', backslashes * 2);
                break;
            }
            else if (arg[i] == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
            }
            else
            {
                sb.Append('\\', backslashes);
                sb.Append(arg[i]);
            }
        }
        sb.Append('"');
    }

    // ===== ジョブオブジェクト関連の P/Invoke =====

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob, int JobObjectInfoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }
}
