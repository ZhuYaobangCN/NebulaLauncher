using System.Drawing;
using Forms = System.Windows.Forms;

namespace NebulaLauncher.Maintenance;

/// <summary>Only presents the uninstall choice; it never starts maintenance or changes data.</summary>
internal sealed class UninstallConfirmationDialog : Forms.Form
{
    private const int ContentWidth = 432;
    private readonly Forms.TableLayoutPanel content;
    private readonly Forms.Label explanation;
    private readonly Forms.CheckBox keep;

    internal bool KeepUserData => keep.Checked;

    internal UninstallConfirmationDialog(bool elevated)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = Forms.AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont;
        Text = "卸载星云启动器";
        StartPosition = Forms.FormStartPosition.CenterScreen;
        FormBorderStyle = Forms.FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoSize = true;
        AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink;

        content = new Forms.TableLayoutPanel
        {
            Dock = Forms.DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink,
            AutoScroll = true,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Forms.Padding(24),
            Margin = Forms.Padding.Empty,
            MinimumSize = new Size(ContentWidth + 48, 0)
        };
        content.ColumnStyles.Add(new Forms.ColumnStyle(Forms.SizeType.Percent, 100));
        for (var row = 0; row < 3; row++) content.RowStyles.Add(new Forms.RowStyle(Forms.SizeType.AutoSize));

        explanation = new Forms.Label
        {
            AutoSize = true,
            MaximumSize = new Size(ContentWidth, 0),
            Margin = Forms.Padding.Empty,
            Text = elevated
                ? "当前以管理员身份运行，无法确认原用户。\n将移除程序并保留用户数据和个人入口。"
                : "卸载星云启动器？\n默认清理本用户的布局、设置及导入快捷方式，原程序和文件保持不变。"
        };
        keep = new Forms.CheckBox
        {
            AutoSize = true,
            MaximumSize = new Size(ContentWidth, 0),
            Margin = new Forms.Padding(0, 18, 0, 0),
            Text = "保留用户数据，便于以后重新安装",
            Checked = elevated,
            Enabled = !elevated
        };
        var actions = new Forms.FlowLayoutPanel
        {
            Dock = Forms.DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink,
            FlowDirection = Forms.FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = new Forms.Padding(0, 24, 0, 0)
        };
        var cancel = CreateButton("取消", Forms.DialogResult.Cancel);
        cancel.Margin = new Forms.Padding(12, 0, 0, 0);
        var confirm = CreateButton("卸载", Forms.DialogResult.OK);
        actions.Controls.AddRange([cancel, confirm]);
        content.Controls.Add(explanation, 0, 0);
        content.Controls.Add(keep, 0, 1);
        content.Controls.Add(actions, 0, 2);
        Controls.Add(content);
        AcceptButton = confirm;
        CancelButton = cancel;
        ResumeLayout(performLayout: true);
    }

    private static Forms.Button CreateButton(string text, Forms.DialogResult result) => new()
    {
        AutoSize = true,
        AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink,
        MinimumSize = new Size(96, 36),
        Padding = new Forms.Padding(12, 6, 12, 6),
        Margin = Forms.Padding.Empty,
        UseVisualStyleBackColor = true,
        Text = text,
        DialogResult = result
    };

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        FitWorkingArea();
    }

    protected override void OnDpiChanged(Forms.DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        FitWorkingArea();
    }

    private void FitWorkingArea()
    {
        var workArea = Forms.Screen.FromControl(this).WorkingArea;
        var scale = DeviceDpi / 96d;
        var outsideMargin = (int)Math.Ceiling(16 * scale);
        MaximumSize = new Size(Math.Max(1, workArea.Width - outsideMargin * 2),
            Math.Max(1, workArea.Height - outsideMargin * 2));
        var frameWidth = Width - ClientSize.Width;
        var available = MaximumSize.Width - frameWidth - content.Padding.Horizontal - Forms.SystemInformation.VerticalScrollBarWidth;
        var width = Math.Max(1, Math.Min((int)Math.Round(ContentWidth * scale), available));
        explanation.MaximumSize = keep.MaximumSize = new Size(width, 0);
        content.MinimumSize = new Size(width + content.Padding.Horizontal, 0);
    }
}
