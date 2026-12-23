namespace v2rayN.Views;

public partial class MsgView
{
    public MsgView()
    {
        InitializeComponent();

        this.WhenActivated(disposables =>
        {
            this.Bind(ViewModel, vm => vm.MsgFilter, v => v.cmbMsgFilter.Text).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.AutoRefresh, v => v.togAutoRefresh.IsChecked).DisposeWith(disposables);

            ViewModel.ShowMsgInteraction.RegisterHandler(interaction =>
            {
                var msg = interaction.Input;
                ShowMsg(msg);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);
        });

        btnCopy.Click += menuMsgViewCopyAll_Click;
        btnClear.Click += menuMsgViewClear_Click;
        menuMsgViewSelectAll.Click += menuMsgViewSelectAll_Click;
        menuMsgViewCopy.Click += menuMsgViewCopy_Click;
        menuMsgViewCopyAll.Click += menuMsgViewCopyAll_Click;
        menuMsgViewClear.Click += menuMsgViewClear_Click;

        cmbMsgFilter.ItemsSource = Global.PresetMsgFilters;
    }

    private readonly Queue<int> _lineLengths = new();

    internal void ShowMsg(string batch)
    {
        // Count logical lines in the incoming batch, not wrapped lines in the entire visual.
        int prior = _lineLengths.Count, start = 0;
        for (int i = 0; i < batch.Length; i++)
        {
            if (batch[i] != '\n') continue;
            _lineLengths.Enqueue(i + 1 - start);
            start = i + 1;
        }
        if (start < batch.Length) _lineLengths.Enqueue(batch.Length - start);
        int trim = 0, skip = 0, limit = ViewModel?.NumMaxMsg ?? 500;
        while (_lineLengths.Count > limit)
        {
            if (prior-- > 0) trim += _lineLengths.Dequeue();
            else skip += _lineLengths.Dequeue();
        }
        Workspace.LogText.Update(txtMsg, trim, batch[skip..], togScrollToEnd.IsChecked == true);
    }

    public void ClearMsg()
    {
        const string cleared = "----- Message cleared -----\n";
        _lineLengths.Clear(); _lineLengths.Enqueue(cleared.Length);
        txtMsg.Text = cleared;
    }

    private void menuMsgViewSelectAll_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        txtMsg.Focus();
        txtMsg.SelectAll();
    }

    private void menuMsgViewCopy_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var data = txtMsg.SelectedText.TrimEx();
        WindowsUtils.SetClipboardData(data);
    }

    private void menuMsgViewCopyAll_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var data = txtMsg.Text;
        WindowsUtils.SetClipboardData(data);
    }

    private void menuMsgViewClear_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        ClearMsg();
    }
}
