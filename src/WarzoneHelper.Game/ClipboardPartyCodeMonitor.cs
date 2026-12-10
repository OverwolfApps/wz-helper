#region PartyCode (disabled: party codes no longer exist in the game; remove the /* */ to re-enable)
/*
using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using GameHelper.Core.Events;
using GameHelper.Core.Monitors;
using GameHelper.Core.Native;

namespace WarzoneHelper.Game
{
    /// <summary>
    /// Watches the Windows clipboard for a party code the user copied in the game's party menu and
    /// emits PARTY_CODE_CHANGED. Catches codes the on-screen OCR can't read.
    /// <para>
    /// A copy only counts when all of these hold, so ordinary 5-letter words copied elsewhere don't:
    /// the game process is running; the clipboard was set by the game (its owner window belongs to
    /// the game, or, for an ownerless copy, the game is the foreground window); and the text is
    /// exactly a code: 5 letters/digits, no surrounding whitespace, all upper or all lower case,
    /// at least one letter (see <see cref="IsPartyCode"/>).
    /// </para>
    /// The clipboard is only opened when its sequence number changed, i.e. something new was copied.
    /// </summary>
    public sealed class ClipboardPartyCodeMonitor : IMonitor
    {
        private readonly EventBus _bus;
        private readonly ProcessTracker _proc;
        private Timer _timer;
        private string _last;
        private uint _lastSequence;
        private static readonly Regex Code = new Regex(@"^(?:[A-Z0-9]{5}|[a-z0-9]{5})$", RegexOptions.Compiled);

        public string Name => "clipboard";

        public ClipboardPartyCodeMonitor(EventBus bus, ProcessTracker proc) { _bus = bus; _proc = proc; }

        public void Start()
        {
            // Whatever is on the clipboard already was copied before we started; ignore it.
            _lastSequence = NativeMethods.GetClipboardSequenceNumber();
            _timer = new Timer(_ => Poll(), null, 2000, 1000);
        }

        public void Stop() { _timer?.Dispose(); _timer = null; }
        public void Dispose() => Stop();

        /// <summary>Whether <paramref name="text"/> (as copied, untrimmed) has the shape of a party code.</summary>
        internal static bool IsPartyCode(string text) =>
            text != null && Code.IsMatch(text) && text.Any(char.IsLetter);

        private void Poll()
        {
            try
            {
                uint seq = NativeMethods.GetClipboardSequenceNumber();
                if (seq == _lastSequence) return;          // nothing new copied: don't open the clipboard
                _lastSequence = seq;
                if (_proc == null || !_proc.IsRunning) return;
                if (!CopiedByGame()) return;

                var t = NativeMethods.ReadClipboardText();
                if (!IsPartyCode(t)) return;
                var code = t.ToUpperInvariant();
                if (code == _last) return;
                _last = code;
                WarzoneEvents.PartyCodeChanged.Emit(_bus, e => e.With("code", code).With("source", "clipboard"));
                _bus.Log($"[clipboard] party code from clipboard: {code}");
            }
            catch (Exception ex) { _bus.Log($"[clipboard] {ex.Message}"); }
        }

        /// <summary>The clipboard's owner window is the game's, or there is no owner and the game is
        /// in the foreground (some apps copy without an owner window).</summary>
        private bool CopiedByGame()
        {
            var pids = _proc.CurrentPids();
            var owner = NativeMethods.GetClipboardOwner();
            int pid = owner != IntPtr.Zero ? NativeMethods.WindowProcessId(owner) : NativeMethods.ForegroundProcessId();
            return pid != 0 && pids.Contains(pid);
        }
    }
}
*/
#endregion
