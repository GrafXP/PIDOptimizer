// PIDOptimizer — GPL-3.0-or-later. See LICENSE.

using System.Globalization;
using BetaflightBlackbox;

namespace PIDOptimizer.App.ViewModels;

/// <summary>
/// A selectable recording within an opened file.
/// </summary>
/// <remarks>
/// Headers are available without decoding, so the picker can show craft name and size
/// immediately; duration only becomes known once the session has been decoded.
/// </remarks>
public sealed class SessionViewModel(BlackboxSession session)
{
    /// <summary>The underlying session.</summary>
    public BlackboxSession Session { get; } = session;

    /// <summary>1-based index within the file.</summary>
    public int Index => Session.Index;

    /// <summary>Text shown in the session selector.</summary>
    public string Display
    {
        get
        {
            string craft = Session.Headers.CraftName;
            string label = string.IsNullOrWhiteSpace(craft) ? $"Session {Index}" : $"Session {Index} · {craft}";
            double megabytes = Session.FrameDataLength / (1024.0 * 1024.0);
            return $"{label}  ({megabytes.ToString("F1", CultureInfo.CurrentCulture)} MB)";
        }
    }

    /// <inheritdoc />
    public override string ToString() => Display;
}
