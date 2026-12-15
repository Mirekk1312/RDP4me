using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace RDP4me
{
    /// <summary>
    /// Sníma celú virtuálnu plochu (všetky monitory), porovná ju s predchádzajúcou snímkou
    /// po dlaždiciach 128×128 a vráti len zmenené dlaždice ako JPEG.
    /// </summary>
    sealed class ScreenCapturer : IDisposable
    {
        const int Tile = 128;

        Bitmap _cur, _prev;
        Size _size;
        bool _full = true;
        readonly ImageCodecInfo _jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        readonly EncoderParameters _params = new EncoderParameters(1);

        public ScreenCapturer(long quality = 70)
        {
            _params.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        }

        /// <summary>Vráti serializovaný rámec alebo null, ak sa nič nezmenilo.</summary>
        public byte[] Capture()
        {
            Rectangle vs = SystemInformation.VirtualScreen;
            if (_cur == null || vs.Size != _size) Reset(vs.Size);

            using (var g = Graphics.FromImage(_cur))
                g.CopyFromScreen(vs.Left, vs.Top, 0, 0, vs.Size, CopyPixelOperation.SourceCopy);

            var changed = new List<Rectangle>();
            var all = new Rectangle(Point.Empty, _size);
            var a = _cur.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            var b = _prev.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                for (int y = 0; y < _size.Height; y += Tile)
                    for (int x = 0; x < _size.Width; x += Tile)
                    {
                        var r = new Rectangle(x, y, Math.Min(Tile, _size.Width - x), Math.Min(Tile, _size.Height - y));
                        if (_full || Differs(a, b, r)) changed.Add(r);
                    }
            }
            finally
            {
                _cur.UnlockBits(a);
                _prev.UnlockBits(b);
            }
            _full = false;

            var frame = _cur;      // nová snímka sa stáva referenčnou
            _cur = _prev;
            _prev = frame;
            if (changed.Count == 0) return null;

            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(_size.Width);
                w.Write(_size.Height);
                w.Write(changed.Count);
                foreach (var r in changed)
                {
                    using (var tile = frame.Clone(r, PixelFormat.Format24bppRgb))
                    using (var ts = new MemoryStream())
                    {
                        tile.Save(ts, _jpeg, _params);
                        w.Write(r.X);
                        w.Write(r.Y);
                        w.Write((int)ts.Length);
                        w.Write(ts.GetBuffer(), 0, (int)ts.Length);
                    }
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>Pri ďalšom snímaní pošle celú obrazovku.</summary>
        public void ForceFull() => _full = true;

        static bool Differs(BitmapData a, BitmapData b, Rectangle r)
        {
            var len = new UIntPtr((uint)(r.Width * 4));
            long baseA = a.Scan0.ToInt64(), baseB = b.Scan0.ToInt64();
            for (int y = r.Top; y < r.Bottom; y++)
            {
                long off = (long)y * a.Stride + r.X * 4L;
                if (Native.memcmp(new IntPtr(baseA + off), new IntPtr(baseB + off), len) != 0) return true;
            }
            return false;
        }

        void Reset(Size size)
        {
            _cur?.Dispose();
            _prev?.Dispose();
            _size = size;
            _cur = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
            _prev = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
            _full = true;
        }

        public void Dispose()
        {
            _cur?.Dispose();
            _prev?.Dispose();
            _params.Dispose();
        }
    }
}
