using Avalonia.Controls;

namespace HuayuanPreview.R2;

internal sealed class AnchoredMenuFlyout : MenuFlyout
{
    internal static void AttachContext(Control anchor, Func<AnchoredMenuFlyout> create)
    {
        anchor.ContextRequested += (_, args) =>
        {
            create().ShowAt(anchor, true);
            args.Handled = true;
        };
    }

    internal void AddAction(string label, Func<Task> action)
    {
        var item = new MenuItem { Header = label };
        item.Click += async (_, _) => await action();
        Items.Add(item);
    }

    protected override Control CreatePresenter()
    {
        var presenter = base.CreatePresenter();
        if (!DesignTokens.ShaderDegrade)
            presenter.Classes.Add("popup-enter");
        return presenter;
    }
}
