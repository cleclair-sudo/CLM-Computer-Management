using Clm.Rr.Core;
using Clm.Rr.WindowsUi;

namespace Clm.Rr.Patron;

internal sealed class PrintConfirmation : Form
{
    public PrintConfirmation(PendingPrint job)
    {
        Text = "Confirm printing";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        TopMost = true;
        ClientSize = new Size(440, 340);
        var layout = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(22),
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true
        };
        AddLine(layout, job.Document);
        AddLine(layout, $"Printer: {job.Printer}");
        AddLine(layout, $"Document pages: {job.Quote.SourcePages}. Billed pages: {job.Quote.Pages} at {Money(job.Quote.PriceCents)} each");
        if (job.Quote.Duplex)
            AddLine(layout, job.Quote.CountDuplexAsTwoPages ? "Double-sided: charge each printed side." : "Double-sided: one charge per sheet.");
        AddLine(layout, $"Current Balance: {Money(job.Quote.BalanceCents)}");
        AddLine(layout, $"Balance after current print: {Money(job.Quote.BalanceAfterCents)}");
        if (job.Quote.BalanceAfterCents < 0)
        {
            AddLine(layout, "Insufficient balance. Ask staff to add print credit or cancel this job.");
        }
        var buttons = new FlowLayoutPanel { AutoSize = true };
        var print = new Button
        {
            Text = "Print",
            AutoSize = true,
            Enabled = job.Quote.BalanceAfterCents >= 0,
            DialogResult = DialogResult.OK
        };
        var cancel = new Button { Text = "Cancel print", AutoSize = true, DialogResult = DialogResult.Cancel, Tag = "secondary" };
        buttons.Controls.AddRange([print, cancel]);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = print;
        CancelButton = cancel;
        AgentTheme.Apply(this);
    }

    private static string Money(long cents) => $"${cents / 100m:0.00}";

    private static void AddLine(FlowLayoutPanel layout, string text)
    {
        layout.Controls.Add(new Label
        {
            Text = text,
            AutoSize = true,
            MaximumSize = new Size(390, 0),
            Margin = new Padding(3, 3, 3, 10)
        });
    }
}
