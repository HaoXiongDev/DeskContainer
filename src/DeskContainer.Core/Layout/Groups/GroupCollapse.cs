namespace DeskContainer.Core;

public static class GroupCollapse
{
    public static int ExpandedTop(LayoutRect bounds, int headerHeight, LayoutRect workArea)
    {
        if (bounds.Bottom <= workArea.Bottom) return bounds.Top;
        int upwardTop = bounds.Top + headerHeight - bounds.Height;
        return upwardTop >= workArea.Top ? upwardTop : Math.Max(workArea.Top, workArea.Bottom - bounds.Height);
    }
}
