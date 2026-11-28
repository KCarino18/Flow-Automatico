using System.Windows;

namespace FlowAutomatico;

public partial class ReviewWindow : Window
{
    readonly DocumentStore _store;
    readonly RunDocument _run;

    public ReviewWindow(DocumentStore store, RunDocument run)
    {
        InitializeComponent();
        _store = store;
        _run = run;
        Summary.Text = string.IsNullOrWhiteSpace(run.PendingSummary)
            ? "This run is waiting for approval."
            : run.PendingSummary;
    }

    void Approve_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_run.WaitingNodeId))
        {
            DialogResult = false;
            return;
        }
        _store.SaveApproval(new ApprovalRecord
        {
            RunId = _run.Id,
            NodeId = _run.WaitingNodeId,
            Granted = true,
            Source = "review-screen"
        });
        DialogResult = true;
    }

    void Reject_Click(object sender, RoutedEventArgs e)
    {
        _run.Status = RunStatus.Cancelled;
        _run.Error = "Rejected from the review screen.";
        _run.FinishedAt = DateTimeOffset.Now;
        _store.SaveRun(_run);
        DialogResult = false;
    }
}
