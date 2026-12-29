using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Horizon.Game.GengDi.Core.Controls
{
    /// <summary>
    /// 轻量温度趋势折线图。
    /// 输入为 "x,y x,y ..." 点串（任意坐标系，控件内部按可视区域归一化），
    /// 自适应渲染渐变面积 + 折线 + 末端圆点，替代原先固定 800×80 的 Canvas 绑定
    /// （Polyline.Points 无法由字符串绑定自动转换，导致曲线不显示）。
    /// </summary>
    public class Sparkline : Control
    {
        public static readonly StyledProperty<string?> PointsProperty =
            AvaloniaProperty.Register<Sparkline, string?>(nameof(Points));

        public static readonly StyledProperty<IBrush?> StrokeProperty =
            AvaloniaProperty.Register<Sparkline, IBrush?>(nameof(Stroke));

        public static readonly StyledProperty<IBrush?> FillProperty =
            AvaloniaProperty.Register<Sparkline, IBrush?>(nameof(Fill));

        public static readonly StyledProperty<double> StrokeThicknessProperty =
            AvaloniaProperty.Register<Sparkline, double>(nameof(StrokeThickness), 2.0);

        public static readonly StyledProperty<bool> ShowEndDotProperty =
            AvaloniaProperty.Register<Sparkline, bool>(nameof(ShowEndDot), true);

        static Sparkline()
        {
            AffectsRender<Sparkline>(PointsProperty, StrokeProperty, FillProperty,
                StrokeThicknessProperty, ShowEndDotProperty);
        }

        public string? Points
        {
            get => GetValue(PointsProperty);
            set => SetValue(PointsProperty, value);
        }

        public IBrush? Stroke
        {
            get => GetValue(StrokeProperty);
            set => SetValue(StrokeProperty, value);
        }

        public IBrush? Fill
        {
            get => GetValue(FillProperty);
            set => SetValue(FillProperty, value);
        }

        public double StrokeThickness
        {
            get => GetValue(StrokeThicknessProperty);
            set => SetValue(StrokeThicknessProperty, value);
        }

        public bool ShowEndDot
        {
            get => GetValue(ShowEndDotProperty);
            set => SetValue(ShowEndDotProperty, value);
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);

            var points = ParsePoints(Points);
            if (points.Count < 2)
            {
                return;
            }

            var width = Bounds.Width;
            var height = Bounds.Height;
            if (width <= 8 || height <= 8)
            {
                return;
            }

            // 留白：左右避开端点裁剪，底部留出面积收口空间
            const double padX = 8;
            const double padTop = 10;
            const double padBottom = 8;
            var minX = points[0].X;
            var maxX = points[0].X;
            var minY = points[0].Y;
            var maxY = points[0].Y;
            for (var i = 1; i < points.Count; i++)
            {
                var p = points[i];
                if (p.X < minX) minX = p.X;
                if (p.X > maxX) maxX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Y > maxY) maxY = p.Y;
            }

            var spanX = maxX - minX;
            if (spanX <= 0) spanX = 1;
            var spanY = maxY - minY;
            if (spanY <= 0) spanY = 1;

            var drawWidth = width - padX * 2;
            var drawHeight = Math.Max(1, height - padTop - padBottom);

            var mapped = new List<Point>(points.Count);
            for (var i = 0; i < points.Count; i++)
            {
                var p = points[i];
                var x = padX + (p.X - minX) / spanX * drawWidth;
                var y = padTop + (1 - (p.Y - minY) / spanY) * drawHeight;
                mapped.Add(new Point(x, y));
            }

            var pen = new Pen(Stroke ?? Brushes.DodgerBlue, StrokeThickness,
                lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

            // 1) 面积填充：曲线 → 底部投影 → 闭合
            if (Fill != null)
            {
                var baseline = height - padBottom + 6;
                var area = new StreamGeometry();
                using (var ctx = area.Open())
                {
                    ctx.BeginFigure(new Point(mapped[0].X, baseline), true);
                    for (var i = 0; i < mapped.Count; i++)
                    {
                        ctx.LineTo(mapped[i]);
                    }
                    ctx.LineTo(new Point(mapped[mapped.Count - 1].X, baseline));
                    ctx.EndFigure(true);
                }
                context.DrawGeometry(Fill, null, area);
            }

            // 2) 折线
            var line = new StreamGeometry();
            using (var ctx = line.Open())
            {
                ctx.BeginFigure(mapped[0], false);
                for (var i = 1; i < mapped.Count; i++)
                {
                    ctx.LineTo(mapped[i]);
                }
                ctx.EndFigure(false);
            }
            context.DrawGeometry(null, pen, line);

            // 3) 末端圆点（实心 + 外圈光晕）
            if (ShowEndDot)
            {
                var last = mapped[mapped.Count - 1];
                IBrush halo = Stroke is ISolidColorBrush solid
                    ? new SolidColorBrush(solid.Color, 0.28)
                    : Brushes.Transparent;
                context.DrawEllipse(halo, null, last, 7, 7);
                context.DrawEllipse(Stroke ?? Brushes.DodgerBlue, null, last, 3.2, 3.2);
            }
        }

        private static List<Point> ParsePoints(string? text)
        {
            var result = new List<Point>();
            if (string.IsNullOrWhiteSpace(text))
            {
                return result;
            }

            var segments = text.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var segment in segments)
            {
                var comma = segment.IndexOf(',');
                if (comma <= 0 || comma >= segment.Length - 1)
                {
                    continue;
                }

                if (double.TryParse(segment.AsSpan(0, comma), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                    double.TryParse(segment.AsSpan(comma + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                {
                    result.Add(new Point(x, y));
                }
            }

            return result;
        }
    }
}
