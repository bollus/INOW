using System;
using System.Windows.Controls;

namespace Inow;

public partial class ToastFace : UserControl
{
    public ToastFace()
    {
        InitializeComponent();
        Actions.Attach(Body, compact: true);
    }

    internal void ShowNotice(Notice notice, DateTime arrived)
    {
        Timestamp.Text = arrived.ToLocalTime().ToString("HH:mm");
        SourceLabel.Value = notice.Source;
        Heading.Value = notice.Title;
        Actions.Set(notice.Title, notice.Subtitle, notice.Message, notice.Bundle);
        Badge.Content = new NoticeBadge(notice);
    }
}
