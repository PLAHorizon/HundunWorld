using FlaxEngine.GUI;

namespace HundunWorld.Game.UI.Ink.ActionBar
{
    /// <summary>
    /// 数字键施放的输入闸门：只要有文本框正持有焦点，1~0 就属于输入内容而不是施放指令。
    /// 只在按下数字键的那一帧做一次树遍历，平时零成本。
    /// </summary>
    public static class ActionBarInputGate
    {
        /// <summary>水墨 UI 的画布根控件，由 MainUIManager 在建好 Canvas 后注入。</summary>
        public static Control UiRoot { get; set; }

        /// <summary>
        /// 数字键进入"绑定模式"（武学页打开期间为真）：此时 1~0 是把选中的已习得技能
        /// 放进当前行对应槽位，而不是施放槽位上的技能。页面负责置位/复位。
        /// </summary>
        public static bool HotkeyAssignmentMode { get; set; }

        public static bool IsTextEntryFocused() => HasFocusedTextBox(UiRoot);

        private static bool HasFocusedTextBox(Control control)
        {
            if (control == null || !control.Visible) return false;
            if (control is TextBox textBox && textBox.IsFocused) return true;

            // 只有容器才有子控件；TextBox 自身不承载界面，不必下钻。
            if (control is not ContainerControl container) return false;

            int children = container.ChildrenCount;
            for (int i = 0; i < children; i++)
            {
                if (HasFocusedTextBox(container.GetChild(i))) return true;
            }
            return false;
        }
    }
}
