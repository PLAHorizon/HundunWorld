using System;
using Avalonia;
using Avalonia.Controls;

namespace Horizon.Game.GengDi.Core.Controls
{
    /// <summary>
    /// 典籍卡片布局面板：按可用宽度自适应列数（不超过 <see cref="MaxColumns"/>），
    /// 列宽均分、行高取该行子项的最大所需高度，支持列间距与行间距。
    /// 典型用法为 ItemsControl 的 ItemsPanel。
    /// </summary>
    public class BookCardsPanel : Panel
    {
        /// <summary>
        /// 最大列数，默认 3。窗口变窄时列数会自动减少。
        /// </summary>
        public static readonly StyledProperty<int> MaxColumnsProperty =
            AvaloniaProperty.Register<BookCardsPanel, int>(nameof(MaxColumns), 3);

        /// <summary>
        /// 单列最小宽度，默认 240。可用宽度不足时据此减少列数。
        /// </summary>
        public static readonly StyledProperty<double> MinItemWidthProperty =
            AvaloniaProperty.Register<BookCardsPanel, double>(nameof(MinItemWidth), 240d);

        /// <summary>
        /// 列间距，默认 0。
        /// </summary>
        public static readonly StyledProperty<double> ColumnSpacingProperty =
            AvaloniaProperty.Register<BookCardsPanel, double>(nameof(ColumnSpacing), 0d);

        /// <summary>
        /// 行间距，默认 0。
        /// </summary>
        public static readonly StyledProperty<double> RowSpacingProperty =
            AvaloniaProperty.Register<BookCardsPanel, double>(nameof(RowSpacing), 0d);

        static BookCardsPanel()
        {
            AffectsMeasure<BookCardsPanel>(MaxColumnsProperty, MinItemWidthProperty, ColumnSpacingProperty, RowSpacingProperty);
            AffectsArrange<BookCardsPanel>(MaxColumnsProperty, MinItemWidthProperty, ColumnSpacingProperty, RowSpacingProperty);
        }

        /// <summary>最大列数。</summary>
        public int MaxColumns
        {
            get => GetValue(MaxColumnsProperty);
            set => SetValue(MaxColumnsProperty, value);
        }

        /// <summary>单列最小宽度。</summary>
        public double MinItemWidth
        {
            get => GetValue(MinItemWidthProperty);
            set => SetValue(MinItemWidthProperty, value);
        }

        /// <summary>列间距。</summary>
        public double ColumnSpacing
        {
            get => GetValue(ColumnSpacingProperty);
            set => SetValue(ColumnSpacingProperty, value);
        }

        /// <summary>行间距。</summary>
        public double RowSpacing
        {
            get => GetValue(RowSpacingProperty);
            set => SetValue(RowSpacingProperty, value);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var children = Children;
            if (children.Count == 0)
            {
                return default;
            }

            var columns = ResolveColumnCount(availableSize.Width);
            var itemWidth = ResolveItemWidth(availableSize.Width, columns);
            var rowSpacing = Math.Max(0d, RowSpacing);

            var totalHeight = 0d;
            var rowCount = 0;

            for (var start = 0; start < children.Count; start += columns)
            {
                var end = Math.Min(start + columns, children.Count);
                var rowHeight = 0d;

                for (var i = start; i < end; i++)
                {
                    children[i].Measure(new Size(itemWidth, double.PositiveInfinity));
                    rowHeight = Math.Max(rowHeight, children[i].DesiredSize.Height);
                }

                totalHeight += rowHeight;
                rowCount++;
            }

            if (rowCount > 1)
            {
                totalHeight += rowSpacing * (rowCount - 1);
            }

            var desiredWidth = double.IsInfinity(availableSize.Width) || double.IsNaN(availableSize.Width)
                ? itemWidth * columns + Math.Max(0d, ColumnSpacing) * (columns - 1)
                : availableSize.Width;

            return new Size(desiredWidth, totalHeight);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var children = Children;
            if (children.Count == 0)
            {
                return finalSize;
            }

            var columns = ResolveColumnCount(finalSize.Width);
            var itemWidth = ResolveItemWidth(finalSize.Width, columns);
            var columnSpacing = Math.Max(0d, ColumnSpacing);
            var rowSpacing = Math.Max(0d, RowSpacing);
            var y = 0d;

            for (var start = 0; start < children.Count; start += columns)
            {
                var end = Math.Min(start + columns, children.Count);
                var rowHeight = 0d;

                for (var i = start; i < end; i++)
                {
                    rowHeight = Math.Max(rowHeight, children[i].DesiredSize.Height);
                }

                for (var i = start; i < end; i++)
                {
                    var column = i - start;
                    var x = column * (itemWidth + columnSpacing);
                    children[i].Arrange(new Rect(x, y, itemWidth, rowHeight));
                }

                y += rowHeight + rowSpacing;
            }

            return finalSize;
        }

        /// <summary>按可用宽度与单列最小宽度计算列数，结果被限制在 [1, MaxColumns]。</summary>
        private int ResolveColumnCount(double availableWidth)
        {
            var maxColumns = Math.Max(1, MaxColumns);

            if (double.IsInfinity(availableWidth) || double.IsNaN(availableWidth) || availableWidth <= 0)
            {
                return maxColumns;
            }

            var minWidth = Math.Max(1d, MinItemWidth);
            var spacing = Math.Max(0d, ColumnSpacing);
            var columns = (int)Math.Floor((availableWidth + spacing) / (minWidth + spacing));

            return Math.Clamp(columns, 1, maxColumns);
        }

        /// <summary>按可用宽度与列数计算单列宽度（扣掉列间距后均分）。</summary>
        private double ResolveItemWidth(double availableWidth, int columns)
        {
            var spacing = Math.Max(0d, ColumnSpacing);

            if (double.IsInfinity(availableWidth) || double.IsNaN(availableWidth) || availableWidth <= 0)
            {
                return Math.Max(1d, MinItemWidth);
            }

            var width = (availableWidth - spacing * (columns - 1)) / columns;
            return Math.Max(1d, width);
        }
    }
}
