using System;
using System.Collections.Generic;
using FlaxEngine;
using FlaxEngine.GUI;

// 多个编辑器插件共用的 UI 组件（自绘非模态选择弹框、自绘文本输入弹框）。
// 复用方式：在插件编辑器模块的 .Build.cs 的 Setup 中加入：
//   options.SourceFiles.Add(System.IO.Path.GetFullPath(System.IO.Path.Combine(FolderPath, "..", "..", "..", "Shared", "EditorUi", "OptionPicker.cs")));
// 然后 using Hundun.EditorUi; 即可直接使用 OptionPickerField / OptionPickerPopup / TextInputPopup。
namespace Hundun.EditorUi
{
    /// <summary>可搜索选择弹框的一项。</summary>
    public sealed class PickerOption
    {
        public string Label { get; set; }
        public string Value { get; set; }
        public string Keywords { get; set; }

        public PickerOption()
        {
        }

        public PickerOption(string label, string value = null, string keywords = null)
        {
            Label = label;
            Value = value;
            Keywords = keywords;
        }
    }

    /// <summary>
    /// 非模态选择弹框：以自绘覆盖层方式贴在所属编辑器窗口上，不创建子控件、不进入原生模态消息循环。
    /// 搜索、过滤、滚动、列表绘制、鼠标与键盘交互全部在单个控件内完成，避免编辑器热重载/焦点/命中测试问题。
    /// </summary>
    public sealed class OptionPickerPopup : Control
    {
        private const float RowHeight = 24f;
        private const float PreferredWidth = 640f;
        private const float PreferredHeight = 560f;
        private const float Padding = 16f;
        private const float TitleHeight = 26f;
        private const float HintHeight = 18f;
        private const float SearchHeight = 26f;
        private const float CountHeight = 16f;
        private const float FooterHeight = 44f;
        private const float ScrollBarWidth = 10f;

        private readonly List<PickerOption> _all = new List<PickerOption>();
        private readonly List<int> _filtered = new List<int>();
        private readonly HashSet<int> _checked = new HashSet<int>();
        private readonly string _title;
        private readonly string _hint;
        private readonly Action<int> _onPicked;
        private readonly Action<List<int>> _onPickedMany;
        private readonly bool _multiSelect;
        private readonly int _maxSelected;
        private ContainerControl _host;
        private Rectangle _dialogRect;
        private Rectangle _titleRect;
        private Rectangle _hintRect;
        private Rectangle _searchRect;
        private Rectangle _countRect;
        private Rectangle _listRect;
        private Rectangle _confirmRect;
        private Rectangle _cancelRect;
        private string _query = string.Empty;
        private int _selectedIndex = -1;
        private int _highlighted;
        private float _scroll;
        private bool _focused;
        private bool _draggingScroll;
        private float _dragStartY;
        private float _dragStartScroll;
        private bool _closed;

        public string SearchPlaceholder { get; set; } = "输入关键字搜索（名称 / 编号）…";

        private OptionPickerPopup(ContainerControl host, string title, string hint, IEnumerable<PickerOption> options,
            int selectedIndex, string searchPlaceholder, Action<int> onPicked,
            bool multiSelect, IEnumerable<int> selectedIndices, Action<List<int>> onPickedMany, int maxSelected)
        {
            _host = host;
            _title = string.IsNullOrEmpty(title) ? "选择选项" : title;
            _hint = hint ?? string.Empty;
            _onPicked = onPicked;
            _onPickedMany = onPickedMany;
            _multiSelect = multiSelect;
            _maxSelected = maxSelected;
            SearchPlaceholder = searchPlaceholder ?? SearchPlaceholder;
            AnchorPreset = AnchorPresets.TopLeft;
            AutoFocus = true;

            if (options != null)
            {
                foreach (var option in options)
                {
                    if (option != null) _all.Add(option);
                }
            }
            _selectedIndex = selectedIndex >= 0 && selectedIndex < _all.Count ? selectedIndex : -1;
            if (selectedIndices != null)
            {
                foreach (var index in selectedIndices)
                {
                    if (index >= 0 && index < _all.Count) _checked.Add(index);
                }
            }
            _highlighted = 0;
        }

        /// <summary>在 <paramref name="anchor"/> 所属的编辑器窗口上弹出单选选择框。</summary>
        public static OptionPickerPopup Show(Control anchor, string title, string hint, IEnumerable<PickerOption> options,
            int selectedIndex, string searchPlaceholder, Action<int> onPicked)
        {
            return ShowInternal(anchor, title, hint, options, selectedIndex, searchPlaceholder, onPicked, false, null, null, 0);
        }

        /// <summary>在 <paramref name="anchor"/> 所属的编辑器窗口上弹出多选选择框，确认后回调所有已勾选下标（按列表顺序）。</summary>
        public static OptionPickerPopup ShowMulti(Control anchor, string title, string hint, IEnumerable<PickerOption> options,
            IEnumerable<int> selectedIndices, string searchPlaceholder, Action<List<int>> onPicked, int maxSelected = 0)
        {
            return ShowInternal(anchor, title, hint, options, -1, searchPlaceholder, null, true, selectedIndices, onPicked, maxSelected);
        }

        private static OptionPickerPopup ShowInternal(Control anchor, string title, string hint, IEnumerable<PickerOption> options,
            int selectedIndex, string searchPlaceholder, Action<int> onPicked,
            bool multiSelect, IEnumerable<int> selectedIndices, Action<List<int>> onPickedMany, int maxSelected)
        {
            var host = FindOverlayHost(anchor);
            if (host == null) return null;
            CloseExisting(host);
            var popup = new OptionPickerPopup(host, title, hint, options, selectedIndex, searchPlaceholder, onPicked,
                multiSelect, selectedIndices, onPickedMany, maxSelected)
            {
                Parent = host,
            };
            try { popup.IndexInParent = host.ChildrenCount - 1; }
            catch { /* 层级调整失败不影响功能 */ }
            popup.Relayout();
            popup.ApplyFilter();
            popup.Focus();
            return popup;
        }

        internal static ContainerControl FindOverlayHost(Control anchor)
        {
            var current = anchor?.Parent;
            ContainerControl top = null;
            while (current != null)
            {
                if (current is FlaxEditor.Windows.EditorWindow) return current;
                top = current;
                current = current.Parent;
            }
            return top;
        }

        internal static void CloseExisting(ContainerControl host)
        {
            if (host == null) return;
            for (var i = host.ChildrenCount - 1; i >= 0; i--)
            {
                var child = host.Children[i];
                if (child is OptionPickerPopup || child is TextInputPopup)
                {
                    child.Parent = null;
                    child.Dispose();
                }
            }
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            if (_closed) return;
            if (_host != null && (Math.Abs(Width - _host.Width) > 0.5f || Math.Abs(Height - _host.Height) > 0.5f))
                Relayout();
        }

        private void Relayout()
        {
            if (_host == null) return;
            var hostWidth = Math.Max(1f, _host.Width);
            var hostHeight = Math.Max(1f, _host.Height);
            Bounds = new Rectangle(0f, 0f, hostWidth, hostHeight);

            var dialogWidth = Math.Min(PreferredWidth, Math.Max(260f, hostWidth - 20f));
            var dialogHeight = Math.Min(PreferredHeight, Math.Max(220f, hostHeight - 20f));
            var dialogX = Math.Max(0f, (hostWidth - dialogWidth) * 0.5f);
            var dialogY = Math.Max(0f, (hostHeight - dialogHeight) * 0.5f);
            _dialogRect = new Rectangle(dialogX, dialogY, dialogWidth, dialogHeight);

            var innerX = dialogX + Padding;
            var innerWidth = Math.Max(60f, dialogWidth - Padding * 2f);
            var y = dialogY + 8f;
            _titleRect = new Rectangle(innerX, y, innerWidth, TitleHeight);
            y += TitleHeight + 2f;
            _hintRect = new Rectangle(innerX, y, innerWidth, HintHeight);
            y += HintHeight + 4f;
            _searchRect = new Rectangle(innerX, y, innerWidth, SearchHeight);
            y += SearchHeight + 4f;
            _countRect = new Rectangle(innerX, y, innerWidth, CountHeight);
            y += CountHeight + 4f;

            var footerTop = dialogY + dialogHeight - FooterHeight;
            var listHeight = Math.Max(40f, footerTop - y - 4f);
            _listRect = new Rectangle(innerX, y, innerWidth, listHeight);
            _cancelRect = new Rectangle(dialogX + dialogWidth - Padding - 84f, footerTop + 10f, 84f, 24f);
            _confirmRect = _multiSelect
                ? new Rectangle(_cancelRect.X - 10f - 84f, footerTop + 10f, 84f, 24f)
                : new Rectangle(0f, 0f, 0f, 0f);
            ClampScroll();
        }

        private static bool Contains(Rectangle rect, Float2 point)
            => point.X >= rect.X && point.Y >= rect.Y && point.X <= rect.Right && point.Y <= rect.Bottom;

        private float TotalHeight => _filtered.Count * RowHeight;

        private float MaxScroll => Math.Max(0f, TotalHeight - _listRect.Height);

        private Rectangle ScrollBarRect
        {
            get
            {
                if (TotalHeight <= _listRect.Height) return new Rectangle(0f, 0f, 0f, 0f);
                return new Rectangle(_listRect.Right - ScrollBarWidth, _listRect.Y, ScrollBarWidth, _listRect.Height);
            }
        }

        private Rectangle ScrollThumbRect
        {
            get
            {
                var total = TotalHeight;
                if (total <= _listRect.Height || total <= 0f) return new Rectangle(0f, 0f, 0f, 0f);
                var trackHeight = _listRect.Height;
                var thumbHeight = Math.Max(24f, trackHeight * _listRect.Height / total);
                var max = MaxScroll;
                var t = max <= 0f ? 0f : _scroll / max;
                return new Rectangle(_listRect.Right - ScrollBarWidth, _listRect.Y + (trackHeight - thumbHeight) * t, ScrollBarWidth, thumbHeight);
            }
        }

        private void ClampScroll()
        {
            var max = MaxScroll;
            if (_scroll < 0f) _scroll = 0f;
            if (_scroll > max) _scroll = max;
        }

        private void ApplyFilter()
        {
            if (_closed) return;
            _filtered.Clear();
            var tokens = (_query ?? string.Empty).Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < _all.Count; i++)
            {
                if (Matches(_all[i], tokens)) _filtered.Add(i);
            }

            _highlighted = 0;
            if (_selectedIndex >= 0)
            {
                var pos = _filtered.IndexOf(_selectedIndex);
                if (pos >= 0) _highlighted = pos;
            }
            _scroll = 0f;
            ClampScroll();
            EnsureHighlightVisible();
        }

        private static bool Matches(PickerOption option, string[] tokens)
        {
            if (option == null) return false;
            if (tokens == null || tokens.Length == 0) return true;
            var label = option.Label ?? string.Empty;
            var value = option.Value ?? string.Empty;
            var keywords = option.Keywords ?? string.Empty;
            for (var i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (label.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (value.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (keywords.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                return false;
            }
            return true;
        }

        private void EnsureHighlightVisible()
        {
            if (_filtered.Count == 0) return;
            var viewHeight = Math.Max(1f, _listRect.Height);
            var top = _highlighted * RowHeight;
            var bottom = top + RowHeight;
            if (top < _scroll) _scroll = top;
            else if (bottom > _scroll + viewHeight) _scroll = bottom - viewHeight;
            ClampScroll();
        }

        private void MoveHighlight(int delta)
        {
            if (_filtered.Count == 0) return;
            var next = _highlighted + delta;
            if (next < 0) next = 0;
            if (next >= _filtered.Count) next = _filtered.Count - 1;
            _highlighted = next;
            EnsureHighlightVisible();
        }

        private void SelectAt(int filteredIndex)
        {
            if (_closed || filteredIndex < 0 || filteredIndex >= _filtered.Count) return;
            var picked = _filtered[filteredIndex];
            if (_multiSelect)
            {
                if (!_checked.Remove(picked))
                {
                    if (_maxSelected <= 0 || _checked.Count < _maxSelected) _checked.Add(picked);
                }
                return;
            }
            var callback = _onPicked;
            CloseInternal();
            callback?.Invoke(picked);
        }

        private void ConfirmMulti()
        {
            if (_closed) return;
            var picked = new List<int>();
            for (var i = 0; i < _all.Count; i++)
            {
                if (_checked.Contains(i)) picked.Add(i);
            }
            var callback = _onPickedMany;
            CloseInternal();
            callback?.Invoke(picked);
        }

        private void SelectHighlighted()
        {
            if (_filtered.Count == 0) return;
            if (_multiSelect)
            {
                SelectAt(_highlighted);
                return;
            }
            SelectAt(_highlighted);
        }

        private void CloseCancel()
        {
            if (_closed) return;
            CloseInternal();
        }

        private void CloseInternal()
        {
            if (_closed) return;
            _closed = true;
            var host = _host;
            _host = null;
            if (Parent != null) Parent = null;
            Dispose();
            try { host?.Focus(); }
            catch { /* 焦点恢复失败不影响关闭 */ }
        }

        public override void OnGotFocus()
        {
            _focused = true;
            base.OnGotFocus();
        }

        public override void OnLostFocus()
        {
            _focused = false;
            base.OnLostFocus();
            if (!_closed) CloseCancel();
        }

        public override bool OnCharInput(char c)
        {
            if (_closed) return true;
            if (c >= 32 && c != 127)
            {
                if (_query.Length < 120) _query += c;
                ApplyFilter();
            }
            return true;
        }

        public override bool OnKeyDown(KeyboardKeys key)
        {
            if (_closed) return true;
            if (key == KeyboardKeys.Backspace)
            {
                if (_query.Length > 0)
                {
                    _query = _query.Substring(0, _query.Length - 1);
                    ApplyFilter();
                }
                return true;
            }
            if (key == KeyboardKeys.Delete)
            {
                if (_query.Length > 0)
                {
                    _query = string.Empty;
                    ApplyFilter();
                }
                return true;
            }
            if (key == KeyboardKeys.Escape)
            {
                CloseCancel();
                return true;
            }
            if (key == KeyboardKeys.Return)
            {
                if (_multiSelect) ConfirmMulti();
                else SelectHighlighted();
                return true;
            }
            if (key == KeyboardKeys.Spacebar && _multiSelect)
            {
                SelectHighlighted();
                return true;
            }
            if (key == KeyboardKeys.ArrowDown) { MoveHighlight(1); return true; }
            if (key == KeyboardKeys.ArrowUp) { MoveHighlight(-1); return true; }
            if (key == KeyboardKeys.PageDown) { MoveHighlight(Math.Max(1, (int)(_listRect.Height / RowHeight))); return true; }
            if (key == KeyboardKeys.PageUp) { MoveHighlight(-Math.Max(1, (int)(_listRect.Height / RowHeight))); return true; }
            if (key == KeyboardKeys.Home) { _highlighted = 0; EnsureHighlightVisible(); return true; }
            if (key == KeyboardKeys.End) { if (_filtered.Count > 0) _highlighted = _filtered.Count - 1; EnsureHighlightVisible(); return true; }
            return true;
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (_closed) return true;
            if (button != MouseButton.Left) return true;
            Focus();
            if (Contains(_cancelRect, location) || !Contains(_dialogRect, location))
            {
                CloseCancel();
                return true;
            }
            if (_multiSelect && Contains(_confirmRect, location))
            {
                ConfirmMulti();
                return true;
            }
            var thumb = ScrollThumbRect;
            if (thumb.Width > 0f && Contains(thumb, location))
            {
                _draggingScroll = true;
                _dragStartY = location.Y;
                _dragStartScroll = _scroll;
                return true;
            }
            if (ScrollBarRect.Width > 0f && Contains(ScrollBarRect, location))
            {
                _scroll += location.Y < thumb.Y ? -_listRect.Height : _listRect.Height;
                ClampScroll();
                return true;
            }
            if (Contains(_listRect, location))
            {
                var localY = location.Y - _listRect.Y + _scroll;
                var pos = (int)Math.Floor(localY / RowHeight);
                if (pos >= 0 && pos < _filtered.Count)
                {
                    _highlighted = pos;
                    SelectAt(pos);
                }
            }
            return true;
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            _draggingScroll = false;
            return true;
        }

        public override void OnMouseMove(Float2 location)
        {
            base.OnMouseMove(location);
            if (_closed) return;
            if (_draggingScroll)
            {
                var trackHeight = _listRect.Height;
                var thumb = ScrollThumbRect;
                var range = Math.Max(1f, trackHeight - thumb.Height);
                var delta = (location.Y - _dragStartY) / range * MaxScroll;
                _scroll = _dragStartScroll + delta;
                ClampScroll();
                return;
            }
            if (Contains(_listRect, location))
            {
                var localY = location.Y - _listRect.Y + _scroll;
                var pos = (int)Math.Floor(localY / RowHeight);
                if (pos >= 0 && pos < _filtered.Count) _highlighted = pos;
            }
        }

        public override bool OnMouseWheel(Float2 location, float delta)
        {
            if (_closed) return true;
            if (!Contains(_dialogRect, location)) return true;
            _scroll -= delta * RowHeight * 3f;
            ClampScroll();
            return true;
        }

        public override void Draw()
        {
            var style = Style.Current;
            Render2D.FillRectangle(new Rectangle(0f, 0f, Width, Height), new Color(0f, 0f, 0f, 0.45f));
            Render2D.FillRectangle(_dialogRect, style.Background);
            Render2D.DrawRectangle(_dialogRect, style.BorderNormal);

            // 标题
            DrawTextClipped(style.FontMedium, _title, _titleRect, style.Foreground);

            // 提示
            var defaultHint = _multiSelect
                ? "勾选需要的条目后点「确定」；支持输入关键字过滤，列表可滚动。"
                : "单击条目即可填入；支持输入关键字过滤，列表可滚动。";
            var hint = string.IsNullOrEmpty(_hint) ? defaultHint : _hint;
            DrawTextClipped(style.FontSmall, hint, _hintRect, style.ForegroundGrey);

            // 搜索框
            Render2D.FillRectangle(_searchRect, style.BackgroundNormal);
            Render2D.DrawRectangle(_searchRect, _focused ? style.BorderHighlighted : style.BorderNormal);
            var searchText = string.IsNullOrEmpty(_query) ? SearchPlaceholder : _query;
            var searchColor = string.IsNullOrEmpty(_query) ? style.ForegroundGrey : style.Foreground;
            DrawTextClipped(style.FontSmall, searchText,
                new Rectangle(_searchRect.X + 6f, _searchRect.Y, Math.Max(0f, _searchRect.Width - 12f), _searchRect.Height), searchColor);

            // 数量
            var countText = _filtered.Count == _all.Count
                ? "共 " + _all.Count.ToString() + " 项"
                : "匹配 " + _filtered.Count.ToString() + " / " + _all.Count.ToString() + " 项";
            if (_multiSelect) countText += " · 已选 " + _checked.Count.ToString() + " 项";
            DrawTextClipped(style.FontSmall, countText, _countRect, style.ForegroundGrey);

            // 列表区域背景
            Render2D.FillRectangle(_listRect, style.BackgroundNormal);
            Render2D.DrawRectangle(_listRect, style.BorderNormal);

            if (_filtered.Count == 0)
            {
                DrawTextClipped(style.FontSmall, "没有匹配的选项，请调整关键字。",
                    new Rectangle(_listRect.X + 8f, _listRect.Y + 10f, Math.Max(0f, _listRect.Width - 16f), RowHeight), style.ForegroundGrey);
            }
            else
            {
                var rowWidth = Math.Max(0f, _listRect.Width - ScrollBarWidth - 2f);
                var first = Math.Max(0, (int)Math.Floor(_scroll / RowHeight));
                var visibleRows = Math.Max(1, (int)Math.Ceiling(_listRect.Height / RowHeight) + 1);
                Render2D.PushClip(new Rectangle(_listRect.X + 1f, _listRect.Y + 1f, Math.Max(0f, _listRect.Width - 2f), Math.Max(0f, _listRect.Height - 2f)));
                for (var i = 0; i < visibleRows; i++)
                {
                    var pos = first + i;
                    if (pos >= _filtered.Count) break;
                    var option = _all[_filtered[pos]];
                    var rowRect = new Rectangle(_listRect.X + 1f, _listRect.Y + pos * RowHeight - _scroll, rowWidth, RowHeight - 1f);
                    var isHighlighted = pos == _highlighted;
                    Render2D.FillRectangle(rowRect, isHighlighted ? style.BackgroundSelected : style.BackgroundNormal);
                    if (isHighlighted) Render2D.DrawRectangle(rowRect, style.BorderSelected);
                    var textOffset = 8f;
                    if (_multiSelect)
                    {
                        var box = new Rectangle(rowRect.X + 8f, rowRect.Y + (rowRect.Height - 14f) * 0.5f, 14f, 14f);
                        Render2D.FillRectangle(box, style.Background);
                        Render2D.DrawRectangle(box, style.BorderNormal);
                        if (_checked.Contains(_filtered[pos]))
                        {
                            Render2D.FillRectangle(new Rectangle(box.X + 3f, box.Y + 3f, 8f, 8f), style.BorderHighlighted);
                        }
                        textOffset = 30f;
                    }
                    DrawTextClipped(style.FontSmall, option.Label ?? string.Empty,
                        new Rectangle(rowRect.X + textOffset, rowRect.Y, Math.Max(0f, rowRect.Width - textOffset - 8f), rowRect.Height),
                        style.Foreground);
                }
                Render2D.PopClip();

                // 滚动条
                var thumb = ScrollThumbRect;
                if (thumb.Width > 0f)
                {
                    Render2D.FillRectangle(ScrollBarRect, style.Background);
                    Render2D.FillRectangle(thumb, style.BorderHighlighted);
                }
            }

            // 取消按钮
            Render2D.FillRectangle(_cancelRect, style.BackgroundHighlighted);
            Render2D.DrawRectangle(_cancelRect, style.BorderNormal);
            DrawTextClipped(style.FontSmall, "取消",
                new Rectangle(_cancelRect.X, _cancelRect.Y + 2f, _cancelRect.Width, _cancelRect.Height - 4f),
                style.Foreground);
            if (_multiSelect)
            {
                Render2D.FillRectangle(_confirmRect, style.BackgroundSelected);
                Render2D.DrawRectangle(_confirmRect, style.BorderHighlighted);
                DrawTextClipped(style.FontSmall, "确定",
                    new Rectangle(_confirmRect.X, _confirmRect.Y + 2f, _confirmRect.Width, _confirmRect.Height - 4f),
                    style.Foreground);
            }
        }

        private static void DrawTextClipped(Font font, string text, Rectangle rect, Color color)
        {
            if (rect.Width <= 0f || rect.Height <= 0f) return;
            Render2D.PushClip(rect);
            Render2D.DrawText(font, text ?? string.Empty, rect, color);
            Render2D.PopClip();
        }
    }

    /// <summary>
    /// 通用弹框选择字段：外观与输入框一致，点击后在所属编辑器窗口上弹出 <see cref="OptionPickerPopup"/>，
    /// 选中条目后回填显示并触发 <see cref="SelectedIndexChanged"/>。
    /// </summary>
    public sealed class OptionPickerField : Control
    {
        private readonly List<string> _items = new List<string>();
        private int _selectedIndex = -1;
        private bool _pressed;

        public event Action<OptionPickerField> SelectedIndexChanged;

        /// <summary>末尾项为“（手动输入…）”时由外部挂上：选中该项只回调处理器，不改变当前选中值。</summary>
        public Action<OptionPickerField> ManualEntryHandler;

        public string DialogTitle { get; set; } = "选择选项";
        public string SearchPlaceholder { get; set; } = "输入关键字搜索（名称 / 编号）…";
        public string EmptyText { get; set; } = "（未选择）";

        public List<string> Items => _items;

        public int SelectedIndex
        {
            get => _selectedIndex;
            set
            {
                var next = _items.Count == 0 ? -1 : Math.Max(0, Math.Min(_items.Count - 1, value));
                if (next == _selectedIndex) return;
                _selectedIndex = next;
                SelectedIndexChanged?.Invoke(this);
            }
        }

        /// <summary>清空当前选中项（用于目录重建后“未匹配到编号”时显示空状态）。</summary>
        public void ClearSelection()
        {
            if (_selectedIndex == -1) return;
            _selectedIndex = -1;
            SelectedIndexChanged?.Invoke(this);
        }

        public string SelectedItem
        {
            get => _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : string.Empty;
            set
            {
                var index = -1;
                if (!string.IsNullOrEmpty(value))
                {
                    for (var i = 0; i < _items.Count; i++)
                    {
                        if (string.Equals(_items[i], value, StringComparison.Ordinal))
                        {
                            index = i;
                            break;
                        }
                    }
                }
                SelectedIndex = index;
            }
        }

        public OptionPickerField()
        {
            AnchorPreset = AnchorPresets.TopLeft;
            Cursor = CursorType.Hand;
        }

        public void ClearItems()
        {
            _items.Clear();
            _selectedIndex = -1;
        }

        public void AddItem(string item)
        {
            _items.Add(item ?? string.Empty);
            if (_selectedIndex < 0) _selectedIndex = 0;
        }

        public void AddItems(IEnumerable<string> items)
        {
            if (items == null) return;
            foreach (var item in items) AddItem(item);
        }

        public void SetItems(IEnumerable<string> items)
        {
            _items.Clear();
            if (items != null)
            {
                foreach (var item in items) _items.Add(item ?? string.Empty);
            }
            if (_items.Count == 0) _selectedIndex = -1;
            else if (_selectedIndex < 0) _selectedIndex = 0;
            else if (_selectedIndex >= _items.Count) _selectedIndex = _items.Count - 1;
        }

        public override void Draw()
        {
            var rect = new Rectangle(0f, 0f, Math.Max(0f, Width - 1f), Math.Max(0f, Height - 1f));
            var style = Style.Current;
            var background = !EnabledInHierarchy
                ? style.BackgroundNormal
                : (_pressed || IsMouseOver ? style.BackgroundHighlighted : style.BackgroundNormal);
            Render2D.FillRectangle(rect, background);
            Render2D.DrawRectangle(rect, IsMouseOver || _pressed ? style.BorderHighlighted : style.BorderNormal);

            var text = _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : EmptyText;
            var textColor = EnabledInHierarchy ? style.Foreground : style.ForegroundDisabled;
            var textRect = new Rectangle(6f, 0f, Math.Max(0f, Width - 24f), Height);
            Render2D.PushClip(textRect);
            Render2D.DrawText(style.FontSmall, text ?? string.Empty, textRect, textColor);
            Render2D.PopClip();
            Render2D.DrawText(style.FontSmall, "v",
                new Rectangle(Math.Max(0f, Width - 18f), 0f, 16f, Height), style.ForegroundGrey);
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left && EnabledInHierarchy)
            {
                _pressed = true;
                return true;
            }
            return base.OnMouseDown(location, button);
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left && _pressed)
            {
                _pressed = false;
                OpenPicker();
                return true;
            }
            return base.OnMouseUp(location, button);
        }

        public override void OnLostFocus()
        {
            _pressed = false;
            base.OnLostFocus();
        }

        public override void OnSubmit()
        {
            OpenPicker();
        }

        private bool IsYesNoOnly()
        {
            if (_items.Count != 2) return false;
            var first = _items[0].Trim();
            var second = _items[1].Trim();
            return (first == "是" && second == "否") || (first == "否" && second == "是");
        }

        private void OpenPicker()
        {
            if (_items.Count == 0) return;
            // 仅有“是/否”两个选项时直接切换，不弹出选择框。
            if (IsYesNoOnly())
            {
                SelectedIndex = _selectedIndex <= 0 ? 1 : 0;
                return;
            }
            var options = new List<PickerOption>(_items.Count);
            for (var i = 0; i < _items.Count; i++)
            {
                options.Add(new PickerOption(_items[i], null, null));
            }
            var field = this;
            OptionPickerPopup.Show(this, DialogTitle, TooltipText, options, _selectedIndex, SearchPlaceholder, picked =>
            {
                if (picked < 0 || picked >= field._items.Count) return;
                if (field.ManualEntryHandler != null && picked == field._items.Count - 1)
                {
                    var handler = field.ManualEntryHandler;
                    handler(field);
                    return;
                }
                field.SelectedIndex = picked;
            });
        }
    }

    /// <summary>
    /// 通用多选弹框字段：外观与输入框一致，点击后在所属编辑器窗口上弹出 <see cref="OptionPickerPopup"/> 多选模式，
    /// 勾选条目后点「确定」回填摘要并触发 <see cref="SelectedIndicesChanged"/>。
    /// </summary>
    public sealed class MultiOptionPickerField : Control
    {
        private readonly List<string> _items = new List<string>();
        private readonly List<int> _selected = new List<int>();
        private bool _pressed;

        public event Action<MultiOptionPickerField> SelectedIndicesChanged;

        public string DialogTitle { get; set; } = "多选";
        public string SearchPlaceholder { get; set; } = "输入关键字搜索（名称 / 编号）…";
        public string EmptyText { get; set; } = "（点击选择，可多选）";

        /// <summary>最多可选数量；0 表示不限制。</summary>
        public int MaxSelected { get; set; }

        public List<string> Items => _items;
        public IReadOnlyList<int> SelectedIndices => _selected;

        public MultiOptionPickerField()
        {
            AnchorPreset = AnchorPresets.TopLeft;
            Cursor = CursorType.Hand;
        }

        public void SetItems(IEnumerable<string> items)
        {
            _items.Clear();
            if (items != null)
            {
                foreach (var item in items) _items.Add(item ?? string.Empty);
            }
            _selected.RemoveAll(i => i < 0 || i >= _items.Count);
        }

        public void SetSelectedIndices(IEnumerable<int> indices)
        {
            _selected.Clear();
            if (indices != null)
            {
                foreach (var index in indices)
                {
                    if (index >= 0 && index < _items.Count && !_selected.Contains(index)) _selected.Add(index);
                }
            }
            _selected.Sort();
        }

        public override void Draw()
        {
            var rect = new Rectangle(0f, 0f, Math.Max(0f, Width - 1f), Math.Max(0f, Height - 1f));
            var style = Style.Current;
            var background = !EnabledInHierarchy
                ? style.BackgroundNormal
                : (_pressed || IsMouseOver ? style.BackgroundHighlighted : style.BackgroundNormal);
            Render2D.FillRectangle(rect, background);
            Render2D.DrawRectangle(rect, IsMouseOver || _pressed ? style.BorderHighlighted : style.BorderNormal);

            var text = EmptyText;
            if (_selected.Count > 0)
            {
                var labels = new List<string>(_selected.Count);
                for (var i = 0; i < _selected.Count; i++)
                {
                    var index = _selected[i];
                    if (index >= 0 && index < _items.Count) labels.Add(_items[index]);
                }
                text = string.Join("、", labels);
            }
            var textColor = EnabledInHierarchy ? style.Foreground : style.ForegroundDisabled;
            var textRect = new Rectangle(6f, 0f, Math.Max(0f, Width - 24f), Height);
            Render2D.PushClip(textRect);
            Render2D.DrawText(style.FontSmall, text ?? string.Empty, textRect, textColor);
            Render2D.PopClip();
            Render2D.DrawText(style.FontSmall, "v",
                new Rectangle(Math.Max(0f, Width - 18f), 0f, 16f, Height), style.ForegroundGrey);
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left && EnabledInHierarchy)
            {
                _pressed = true;
                return true;
            }
            return base.OnMouseDown(location, button);
        }

        public override bool OnMouseUp(Float2 location, MouseButton button)
        {
            if (button == MouseButton.Left && _pressed)
            {
                _pressed = false;
                OpenPicker();
                return true;
            }
            return base.OnMouseUp(location, button);
        }

        public override void OnLostFocus()
        {
            _pressed = false;
            base.OnLostFocus();
        }

        public override void OnSubmit()
        {
            OpenPicker();
        }

        private void OpenPicker()
        {
            if (_items.Count == 0) return;
            var options = new List<PickerOption>(_items.Count);
            for (var i = 0; i < _items.Count; i++)
            {
                options.Add(new PickerOption(_items[i], null, null));
            }
            var field = this;
            OptionPickerPopup.ShowMulti(this, DialogTitle, TooltipText, options, _selected, SearchPlaceholder, picked =>
            {
                field.SetSelectedIndices(picked);
                field.SelectedIndicesChanged?.Invoke(field);
            }, MaxSelected);
        }
    }

    /// <summary>
    /// 非模态单行文本输入弹框：自绘覆盖层，回车确定、Esc 取消、点击遮罩取消。
    /// </summary>
    public sealed class TextInputPopup : Control
    {
        private const float PreferredWidth = 420f;
        private const float PreferredHeight = 170f;
        private readonly Action<string> _onSubmit;
        private readonly string _title;
        private readonly string _hint;
        private readonly string _initialText;
        private ContainerControl _host;
        private Rectangle _dialogRect;
        private Rectangle _titleRect;
        private Rectangle _hintRect;
        private Rectangle _inputRect;
        private Rectangle _okRect;
        private Rectangle _cancelRect;
        private string _text;
        private bool _focused;
        private bool _closed;

        private TextInputPopup(ContainerControl host, string title, string hint, string initial, Action<string> onSubmit)
        {
            _host = host;
            _title = string.IsNullOrEmpty(title) ? "输入" : title;
            _hint = hint ?? string.Empty;
            _initialText = initial ?? string.Empty;
            _text = _initialText;
            _onSubmit = onSubmit;
            AnchorPreset = AnchorPresets.TopLeft;
            AutoFocus = true;
        }

        public static TextInputPopup Show(Control anchor, string title, string hint, string initial, Action<string> onSubmit)
        {
            var host = OptionPickerPopup.FindOverlayHost(anchor);
            if (host == null) return null;
            OptionPickerPopup.CloseExisting(host);
            var popup = new TextInputPopup(host, title, hint, initial, onSubmit)
            {
                Parent = host,
            };
            try { popup.IndexInParent = host.ChildrenCount - 1; }
            catch { /* 层级调整失败不影响功能 */ }
            popup.Relayout();
            popup.Focus();
            return popup;
        }

        public override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            if (_closed || _host == null) return;
            if (Math.Abs(Width - _host.Width) > 0.5f || Math.Abs(Height - _host.Height) > 0.5f) Relayout();
        }

        private void Relayout()
        {
            if (_host == null) return;
            var hostWidth = Math.Max(1f, _host.Width);
            var hostHeight = Math.Max(1f, _host.Height);
            Bounds = new Rectangle(0f, 0f, hostWidth, hostHeight);
            var dialogWidth = Math.Min(PreferredWidth, Math.Max(240f, hostWidth - 20f));
            var dialogHeight = Math.Min(PreferredHeight, Math.Max(130f, hostHeight - 20f));
            _dialogRect = new Rectangle(
                Math.Max(0f, (hostWidth - dialogWidth) * 0.5f),
                Math.Max(0f, (hostHeight - dialogHeight) * 0.5f),
                dialogWidth,
                dialogHeight);

            var innerX = _dialogRect.X + 14f;
            var innerWidth = Math.Max(60f, _dialogRect.Width - 28f);
            var y = _dialogRect.Y + 8f;
            _titleRect = new Rectangle(innerX, y, innerWidth, 22f);
            y += 26f;
            _hintRect = new Rectangle(innerX, y, innerWidth, 34f);
            y += 38f;
            _inputRect = new Rectangle(innerX, y, innerWidth, 26f);
            var buttonY = _dialogRect.Bottom - 36f;
            _okRect = new Rectangle(_dialogRect.Right - 14f - 72f - 8f - 72f, buttonY, 72f, 24f);
            _cancelRect = new Rectangle(_dialogRect.Right - 14f - 72f, buttonY, 72f, 24f);
        }

        private static bool Contains(Rectangle rect, Float2 point)
            => point.X >= rect.X && point.Y >= rect.Y && point.X <= rect.Right && point.Y <= rect.Bottom;

        public override void OnGotFocus()
        {
            _focused = true;
            base.OnGotFocus();
        }

        public override void OnLostFocus()
        {
            _focused = false;
            base.OnLostFocus();
            if (!_closed) CloseCancel();
        }

        public override bool OnCharInput(char c)
        {
            if (_closed) return true;
            if (c >= 32 && c != 127)
            {
                if (_text.Length < 256) _text += c;
            }
            return true;
        }

        public override bool OnKeyDown(KeyboardKeys key)
        {
            if (_closed) return true;
            if (key == KeyboardKeys.Backspace)
            {
                if (_text.Length > 0) _text = _text.Substring(0, _text.Length - 1);
                return true;
            }
            if (key == KeyboardKeys.Delete)
            {
                _text = string.Empty;
                return true;
            }
            if (key == KeyboardKeys.Return)
            {
                Submit();
                return true;
            }
            if (key == KeyboardKeys.Escape)
            {
                CloseCancel();
                return true;
            }
            return true;
        }

        public override bool OnMouseDown(Float2 location, MouseButton button)
        {
            if (_closed) return true;
            if (button != MouseButton.Left) return true;
            Focus();
            if (Contains(_okRect, location))
            {
                Submit();
                return true;
            }
            if (Contains(_cancelRect, location) || !Contains(_dialogRect, location))
            {
                CloseCancel();
                return true;
            }
            return true;
        }

        public override void Draw()
        {
            var style = Style.Current;
            Render2D.FillRectangle(new Rectangle(0f, 0f, Width, Height), new Color(0f, 0f, 0f, 0.45f));
            Render2D.FillRectangle(_dialogRect, style.Background);
            Render2D.DrawRectangle(_dialogRect, style.BorderNormal);

            DrawTextClipped(style.FontMedium, _title, _titleRect, style.Foreground);
            DrawTextClipped(style.FontSmall, _hint, _hintRect, style.ForegroundGrey);

            Render2D.FillRectangle(_inputRect, style.BackgroundNormal);
            Render2D.DrawRectangle(_inputRect, _focused ? style.BorderHighlighted : style.BorderNormal);
            var text = string.IsNullOrEmpty(_text) ? "输入后按回车或点『确定』" : _text;
            var color = string.IsNullOrEmpty(_text) ? style.ForegroundGrey : style.Foreground;
            DrawTextClipped(style.FontSmall, text,
                new Rectangle(_inputRect.X + 6f, _inputRect.Y, Math.Max(0f, _inputRect.Width - 12f), _inputRect.Height), color);

            Render2D.FillRectangle(_okRect, style.BackgroundHighlighted);
            Render2D.DrawRectangle(_okRect, style.BorderNormal);
            DrawTextClipped(style.FontSmall, "确定",
                new Rectangle(_okRect.X, _okRect.Y + 2f, _okRect.Width, _okRect.Height - 4f), style.Foreground);
            Render2D.FillRectangle(_cancelRect, style.BackgroundHighlighted);
            Render2D.DrawRectangle(_cancelRect, style.BorderNormal);
            DrawTextClipped(style.FontSmall, "取消",
                new Rectangle(_cancelRect.X, _cancelRect.Y + 2f, _cancelRect.Width, _cancelRect.Height - 4f), style.Foreground);
        }

        private static void DrawTextClipped(Font font, string text, Rectangle rect, Color color)
        {
            if (rect.Width <= 0f || rect.Height <= 0f) return;
            Render2D.PushClip(rect);
            Render2D.DrawText(font, text ?? string.Empty, rect, color);
            Render2D.PopClip();
        }

        private void Submit()
        {
            if (_closed) return;
            var text = (_text ?? string.Empty).Trim();
            var callback = _onSubmit;
            CloseInternal();
            callback?.Invoke(text);
        }

        private void CloseCancel()
        {
            if (_closed) return;
            CloseInternal();
        }

        private void CloseInternal()
        {
            if (_closed) return;
            _closed = true;
            var host = _host;
            _host = null;
            if (Parent != null) Parent = null;
            Dispose();
            try { host?.Focus(); }
            catch { /* 焦点恢复失败不影响关闭 */ }
        }
    }
}
