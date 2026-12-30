using Juxta.Core;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Windows.Foundation;

namespace Juxta;

/// <summary>
/// The pane draws its rows itself, so it describes the visible ones to screen readers as list items: "Line 30,
/// modified: ip address …". Only visible rows, so the cost doesn't grow with the file.
/// </summary>
internal sealed partial class DiffPanePeer(DiffPane pane) : FrameworkElementAutomationPeer(pane), ISelectionProvider, IValueProvider
{
    private readonly Dictionary<int, RowPeer> _rows = [];

    public void RowsChanged()
    {
        _rows.Clear();
        RaiseAutomationEvent(AutomationEvents.StructureChanged);
    }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;
    protected override string GetClassNameCore() => nameof(DiffPane);
    protected override string GetNameCore() => pane.AccessibleName;
    protected override object? GetPatternCore(PatternInterface pattern) =>
        pattern is PatternInterface.Selection or PatternInterface.Value ? this : base.GetPatternCore(pattern);

    protected override IList<AutomationPeer> GetChildrenCore()
    {
        var visible = pane.VisibleRows;
        // Rows far off screen are forgotten, so scrolling a long file doesn't keep them all.
        if (_rows.Count > visible.Length * 4 + 100)
            foreach (int row in _rows.Keys.Where(row => !visible.Contains(row)).ToList()) _rows.Remove(row);
        return [.. Enumerable.Range(visible.Start, visible.Length).Select(Row)];
    }

    protected override AutomationPeer GetPeerFromPointCore(Point point)
    {
        foreach (var row in GetChildrenCore())
            if (row.GetBoundingRectangle().Contains(point)) return row;
        return this;
    }

    private RowPeer Row(int row)
    {
        if (!_rows.TryGetValue(row, out var peer))
        {
            _rows[row] = peer = new(this, pane, row);
            peer.SetParent(this);
        }
        return peer;
    }

    internal IRawElementProviderSimple Provider => ProviderFromPeer(this);

    public bool CanSelectMultiple => true;
    public bool IsSelectionRequired => false;
    public IRawElementProviderSimple[] GetSelection()
    {
        var visible = pane.VisibleRows;
        return [.. Enumerable.Range(visible.Start, visible.Length).Where(row => pane.SelectedSpan(row) is not null)
            .Select(row => ProviderFromPeer(Row(row)))];
    }

    // The selected text, as copying it would give, so part of a line can be read.
    public bool IsReadOnly => true;
    public string Value => pane.SelectedText;
    public void SetValue(string value) => throw new ElementNotEnabledException();

    /// <summary>One visible row. Name and place are found when asked for, so they follow scrolling.</summary>
    private sealed partial class RowPeer(DiffPanePeer parent, DiffPane pane, int row) : AutomationPeer, ISelectionItemProvider
    {
        protected override string GetNameCore() => pane.AccessibleRow(row);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
        protected override string GetClassNameCore() => "DiffRow";
        protected override string GetAutomationIdCore() => $"{pane.Side}{row}";
        protected override bool IsContentElementCore() => true;
        protected override bool IsControlElementCore() => true;
        protected override bool IsEnabledCore() => true;
        protected override bool IsOffscreenCore() => !pane.VisibleRows.Contains(row);
        protected override int GetPositionInSetCore() => row + 1;
        protected override object? GetPatternCore(PatternInterface pattern) => pattern == PatternInterface.SelectionItem ? this : null;

        protected override Rect GetBoundingRectangleCore()
        {
            // The pane's rectangle is in the units a screen reader wants; the row is a slice of it.
            var whole = parent.GetBoundingRectangle();
            if (pane.ActualHeight <= 0) return whole;
            double scale = whole.Height / pane.ActualHeight;
            var area = pane.RowArea(row);
            return new(whole.X, whole.Y + area.Y * scale, whole.Width, area.Height * scale);
        }

        public bool IsSelected => pane.SelectedSpan(row) is not null;
        public IRawElementProviderSimple SelectionContainer => parent.Provider;
        public void AddToSelection() => throw new InvalidOperationException();
        public void RemoveFromSelection() => throw new InvalidOperationException();
        public void Select() => throw new InvalidOperationException();
    }
}
