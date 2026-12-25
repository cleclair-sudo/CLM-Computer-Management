namespace Clm.Rr.WindowsUi;

internal static class AgentTheme
{
    public static Control Header(string title, string subtitle)
    {
        var header = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 96,
            Padding = new Padding(22, 16, 22, 12),
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false
        };
        var heading = new Label
        {
            Text = title,
            AutoSize = true,
            Font = new Font("Segoe UI", 15F, FontStyle.Bold)
        };
        var detail = new Label
        {
            Text = subtitle,
            AutoSize = true,
            Margin = new Padding(3, 5, 3, 0)
        };
        if (!SystemInformation.HighContrast)
        {
            header.BackColor = Color.FromArgb(21, 44, 57);
            heading.ForeColor = Color.White;
            detail.ForeColor = Color.FromArgb(198, 219, 220);
        }

        header.Controls.Add(heading);
        header.Controls.Add(detail);
        return header;
    }

    public static void Apply(Control container)
    {
        if (SystemInformation.HighContrast)
        {
            return;
        }

        container.BackColor = Color.FromArgb(245, 248, 249);
        container.ForeColor = Color.FromArgb(32, 49, 64);
        container.Font = new Font("Segoe UI", 9.5F);
        StyleChildren(container);
    }

    private static void StyleChildren(Control parent)
    {
        foreach (Control control in parent.Controls)
        {
            if (control is Button button)
            {
                var secondary = Equals(button.Tag, "secondary");
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderSize = secondary ? 1 : 0;
                button.FlatAppearance.BorderColor = Color.FromArgb(183, 205, 206);
                button.FlatAppearance.MouseOverBackColor = secondary
                    ? Color.FromArgb(231, 242, 240) : Color.FromArgb(5, 102, 95);
                button.BackColor = secondary ? Color.White : Color.FromArgb(8, 124, 117);
                button.ForeColor = secondary ? Color.FromArgb(32, 65, 75) : Color.White;
                button.UseVisualStyleBackColor = false;
                button.Cursor = Cursors.Hand;
                if (button.AutoSize)
                {
                    button.Padding = new Padding(10, 5, 10, 5);
                }
            }
            else if (control is TextBox text)
            {
                text.BorderStyle = BorderStyle.FixedSingle;
            }

            StyleChildren(control);
        }
    }
}
