using System;
using System.IO;
using System.Media;

namespace EyeCare
{
    /// <summary>在内存里合成柔和的“叮咚”提示音，不需要额外的声音文件。</summary>
    static class Chime
    {
        static SoundPlayer player;
        static byte[] restStart, restEnd;

        public static void RestStart()
        {
            if (restStart == null) restStart = Make(new double[] { 659.25, 523.25 }, 0.42, 1.6);
            Play(restStart);
        }

        public static void RestEnd()
        {
            if (restEnd == null) restEnd = Make(new double[] { 523.25, 659.25, 783.99 }, 0.22, 1.4);
            Play(restEnd);
        }

        static void Play(byte[] wav)
        {
            try
            {
                if (player != null) player.Stop();
                player = new SoundPlayer(new MemoryStream(wav));
                player.Play();
            }
            catch { }
        }

        static byte[] Make(double[] freqs, double gap, double dur)
        {
            const int sr = 22050;
            int total = (int)(sr * (gap * (freqs.Length - 1) + dur));
            double[] buf = new double[total];
            for (int n = 0; n < freqs.Length; n++)
            {
                int start = (int)(n * gap * sr);
                int len = (int)(dur * sr);
                double f = freqs[n];
                for (int t = 0; t < len && start + t < total; t++)
                {
                    double sec = (double)t / sr;
                    double env = Math.Min(1.0, sec / 0.008) * Math.Exp(-sec * 3.2);
                    double s = Math.Sin(2 * Math.PI * f * sec)
                             + 0.28 * Math.Sin(2 * Math.PI * f * 2 * sec) * Math.Exp(-sec * 4)
                             + 0.08 * Math.Sin(2 * Math.PI * f * 3.01 * sec) * Math.Exp(-sec * 6);
                    buf[start + t] += s * env;
                }
            }
            double peak = 0.0001;
            for (int i = 0; i < total; i++) peak = Math.Max(peak, Math.Abs(buf[i]));
            double gain = 0.33 * 32767 / peak;

            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            w.Write(new char[] { 'R', 'I', 'F', 'F' });
            w.Write(36 + total * 2);
            w.Write(new char[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
            w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(sr); w.Write(sr * 2); w.Write((short)2); w.Write((short)16);
            w.Write(new char[] { 'd', 'a', 't', 'a' });
            w.Write(total * 2);
            for (int i = 0; i < total; i++)
            {
                // 结尾 30ms 淡出，避免“咔哒”声
                double fade = Math.Min(1.0, (total - i) / (0.03 * sr));
                w.Write((short)(buf[i] * gain * fade));
            }
            w.Flush();
            return ms.ToArray();
        }
    }
}
