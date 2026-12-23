using System.Windows.Controls;

namespace v2rayN.Workspace;

// Batch both ends of the edit so WPF need not reformat the whole document or
// force synchronous layout via TextBox.ScrollToEnd on every incoming batch.
internal static class LogText
{
    internal static void Update(TextBox box, int trim, string addition, bool follow)
    {
        int start = box.SelectionStart, length = box.SelectionLength;
        using (box.DeclareChangeBlock())
        {
            if (trim > 0)
            {
                box.Select(0, trim);
                box.SelectedText = string.Empty;
            }
            if (addition.Length != 0) box.AppendText(addition);
            if (trim > 0 || length != 0)
            {
                int left = Math.Max(0, start - trim);
                box.Select(left, Math.Max(0, start + length - trim - left));
            }
        }
        if (follow && length == 0 && box.Template?.FindName("PART_ContentHost", box) is ScrollViewer scroll)
            scroll.ScrollToBottom();
    }
}
