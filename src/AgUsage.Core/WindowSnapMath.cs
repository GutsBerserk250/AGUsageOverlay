using System;

namespace AgUsage.Core
{
    public struct PointI : IEquatable<PointI>
    {
        public int X { get; set; }
        public int Y { get; set; }

        public PointI(int x, int y) : this()
        {
            X = x;
            Y = y;
        }

        public bool Equals(PointI other)
        {
            return X == other.X && Y == other.Y;
        }

        public override bool Equals(object obj)
        {
            return obj is PointI && Equals((PointI)obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                return (X * 397) ^ Y;
            }
        }

        public static bool operator ==(PointI left, PointI right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(PointI left, PointI right)
        {
            return !left.Equals(right);
        }

        public override string ToString()
        {
            return "(" + X + ", " + Y + ")";
        }
    }

    public struct RectI : IEquatable<RectI>
    {
        public int Left { get; set; }
        public int Top { get; set; }
        public int Right { get; set; }
        public int Bottom { get; set; }

        public RectI(int left, int top, int right, int bottom) : this()
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }

        public int Width => Right > Left ? Right - Left : 0;
        public int Height => Bottom > Top ? Bottom - Top : 0;
        public bool IsEmpty => Right <= Left || Bottom <= Top;

        public bool Contains(int x, int y)
        {
            return !IsEmpty && x >= Left && x < Right && y >= Top && y < Bottom;
        }

        public long IntersectionArea(int x, int y, int width, int height)
        {
            if (IsEmpty || width <= 0 || height <= 0)
                return 0;

            long ix0 = Math.Max((long)Left, x);
            long iy0 = Math.Max((long)Top, y);
            long ix1 = Math.Min((long)Right, (long)x + width);
            long iy1 = Math.Min((long)Bottom, (long)y + height);
            if (ix1 <= ix0 || iy1 <= iy0)
                return 0;

            return (ix1 - ix0) * (iy1 - iy0);
        }

        public bool Equals(RectI other)
        {
            return Left == other.Left
                && Top == other.Top
                && Right == other.Right
                && Bottom == other.Bottom;
        }

        public override bool Equals(object obj)
        {
            return obj is RectI && Equals((RectI)obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Left;
                hash = (hash * 397) ^ Top;
                hash = (hash * 397) ^ Right;
                hash = (hash * 397) ^ Bottom;
                return hash;
            }
        }

        public static bool operator ==(RectI left, RectI right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(RectI left, RectI right)
        {
            return !left.Equals(right);
        }

        public override string ToString()
        {
            return "[" + Left + ", " + Top + ", " + Right + ", " + Bottom + "]";
        }
    }

    /// <summary>
    /// Pure multi-monitor clamping and edge/corner snapping math (net48 + net8.0).
    /// </summary>
    public static class WindowSnapMath
    {
        public const int DefaultSnapThresholdDip = 16;

        public static int GetSnapThresholdPx(float dpiScale)
        {
            int px = DpiScaleMath.DipToPx(DefaultSnapThresholdDip, DpiScaleMath.ClampDpiScale(dpiScale));
            return Math.Max(4, px);
        }

        public static PointI ClampToWorkArea(int x, int y, int width, int height, RectI workArea)
        {
            if (workArea.IsEmpty)
                return new PointI(x, y);

            int w = width > 0 ? width : 0;
            int h = height > 0 ? height : 0;

            int cx;
            if (w >= workArea.Width)
            {
                cx = workArea.Left;
            }
            else
            {
                int maxX = workArea.Right - w;
                cx = x < workArea.Left ? workArea.Left : (x > maxX ? maxX : x);
            }

            int cy;
            if (h >= workArea.Height)
            {
                cy = workArea.Top;
            }
            else
            {
                int maxY = workArea.Bottom - h;
                cy = y < workArea.Top ? workArea.Top : (y > maxY ? maxY : y);
            }

            return new PointI(cx, cy);
        }

        public static PointI SnapAndClamp(
            int rawX,
            int rawY,
            int width,
            int height,
            RectI workArea,
            bool snapEnabled,
            int thresholdPx)
        {
            if (workArea.IsEmpty)
                return new PointI(rawX, rawY);

            int w = width > 0 ? width : 0;
            int h = height > 0 ? height : 0;
            int x = rawX;
            int y = rawY;

            if (snapEnabled && thresholdPx > 0)
            {
                if (w < workArea.Width)
                {
                    int rightEdgeX = workArea.Right - w;
                    long distLeft = Math.Abs((long)x - workArea.Left);
                    long distRight = Math.Abs((long)x - rightEdgeX);
                    if (distLeft <= thresholdPx && distLeft <= distRight)
                        x = workArea.Left;
                    else if (distRight <= thresholdPx)
                        x = rightEdgeX;
                }

                if (h < workArea.Height)
                {
                    int bottomEdgeY = workArea.Bottom - h;
                    long distTop = Math.Abs((long)y - workArea.Top);
                    long distBottom = Math.Abs((long)y - bottomEdgeY);
                    if (distTop <= thresholdPx && distTop <= distBottom)
                        y = workArea.Top;
                    else if (distBottom <= thresholdPx)
                        y = bottomEdgeY;
                }
            }

            return ClampToWorkArea(x, y, w, h, workArea);
        }

        public static bool IsVisibleOnAnyMonitor(
            int x,
            int y,
            int width,
            int height,
            RectI[] monitorWorkAreas,
            int minOverlapPx = 32)
        {
            if (monitorWorkAreas == null || monitorWorkAreas.Length == 0 || width <= 0 || height <= 0)
                return false;

            int requestedOverlap = minOverlapPx > 0 ? minOverlapPx : 1;
            int reqW = Math.Min(requestedOverlap, width);
            int reqH = Math.Min(requestedOverlap, height);

            long right = (long)x + width;
            long bottom = (long)y + height;

            for (int i = 0; i < monitorWorkAreas.Length; i++)
            {
                RectI wa = monitorWorkAreas[i];
                if (wa.IsEmpty)
                    continue;

                long overlapW = Math.Min(right, wa.Right) - Math.Max((long)x, wa.Left);
                long overlapH = Math.Min(bottom, wa.Bottom) - Math.Max((long)y, wa.Top);
                if (overlapW >= reqW && overlapH >= reqH)
                    return true;
            }

            return false;
        }

        public static RectI SelectMonitorWorkArea(
            int x,
            int y,
            int width,
            int height,
            RectI[] monitorWorkAreas,
            RectI primaryWorkArea)
        {
            if (monitorWorkAreas == null || monitorWorkAreas.Length == 0)
                return primaryWorkArea;

            int w = width > 0 ? width : 0;
            int h = height > 0 ? height : 0;
            int centerX = (int)((long)x + (w / 2));
            int centerY = (int)((long)y + (h / 2));

            for (int i = 0; i < monitorWorkAreas.Length; i++)
            {
                RectI wa = monitorWorkAreas[i];
                if (!wa.IsEmpty && wa.Contains(centerX, centerY))
                    return wa;
            }

            long bestArea = 0;
            RectI bestWa = primaryWorkArea;
            for (int i = 0; i < monitorWorkAreas.Length; i++)
            {
                RectI wa = monitorWorkAreas[i];
                if (wa.IsEmpty)
                    continue;

                long area = wa.IntersectionArea(x, y, w, h);
                if (area > bestArea)
                {
                    bestArea = area;
                    bestWa = wa;
                }
            }

            return bestWa;
        }
    }
}
