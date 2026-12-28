using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ZennoVibe.MailClient;

/// <summary>
/// The stock track sizes the thumb from the viewport ratio and ignores Thumb.MinHeight.
/// This one draws that same thumb three times longer, and never lets it cover the whole track.
/// </summary>
internal sealed class LongThumbTrack : Track
{
    public const double LengthScale = 3;
    private const double MaxTrackFraction = 0.85;

    private static readonly FieldInfo DensityField =
        typeof(Track).GetField("_density", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static readonly FieldInfo ThumbCenterField =
        typeof(Track).GetField("_thumbCenterOffset", BindingFlags.Instance | BindingFlags.NonPublic)!;

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var result = base.ArrangeOverride(arrangeSize);
        if (double.IsNaN(ViewportSize) || Thumb == null || Visibility != Visibility.Visible)
            return result;

        var vertical = Orientation == Orientation.Vertical;
        var trackLength = vertical ? arrangeSize.Height : arrangeSize.Width;
        var natural = vertical ? Thumb.RenderSize.Height : Thumb.RenderSize.Width;
        if (natural < 1 || trackLength < 1)
            return result;

        var longer = Math.Min(trackLength * MaxTrackFraction, natural * LengthScale);
        if (longer <= natural + 0.5)
            return result;

        var range = Math.Max(0, Maximum - Minimum);
        var valueOffset = Math.Min(range, Math.Max(0, Value - Minimum));
        var remaining = trackLength - longer;
        var decrease = range <= 0 ? 0 : remaining * valueOffset / range;
        var increase = remaining - decrease;

        ArrangePieces(arrangeSize, vertical, decrease, longer, increase);

        if (range > 0 && remaining > 0)
            DensityField.SetValue(this, range / remaining);

        ThumbCenterField.SetValue(this, (vertical
            ? (IsDirectionReversed ? decrease : increase)
            : (IsDirectionReversed ? increase : decrease)) + longer * 0.5);

        return result;
    }

    private void ArrangePieces(Size arrangeSize, bool vertical, double decrease, double thumb, double increase)
    {
        var offset = new Point();
        var piece = arrangeSize;
        var reversed = IsDirectionReversed;

        if (vertical)
        {
            offset.Y = reversed ? decrease + thumb : 0;
            piece.Height = increase;
            IncreaseRepeatButton?.Arrange(new Rect(offset, piece));

            offset.Y = reversed ? 0 : increase + thumb;
            piece.Height = decrease;
            DecreaseRepeatButton?.Arrange(new Rect(offset, piece));

            offset.Y = reversed ? decrease : increase;
            piece.Height = thumb;
            Thumb?.Arrange(new Rect(offset, piece));
            return;
        }

        offset.X = reversed ? increase + thumb : 0;
        piece.Width = decrease;
        DecreaseRepeatButton?.Arrange(new Rect(offset, piece));

        offset.X = reversed ? 0 : decrease + thumb;
        piece.Width = increase;
        IncreaseRepeatButton?.Arrange(new Rect(offset, piece));

        offset.X = reversed ? increase : decrease;
        piece.Width = thumb;
        Thumb?.Arrange(new Rect(offset, piece));
    }
}
