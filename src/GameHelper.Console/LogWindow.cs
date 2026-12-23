using System;
using System.Drawing;
using System.Windows.Forms;

namespace GameHelper.ConsoleHost
{
    /// <summary>Console-style window showing the helper's output. Closing it only hides it.</summary>
    internal sealed class LogWindow : Form
    {
        private const int MaxChars = 2_000_000;
        private readonly LogBuffer _buffer;
        private readonly TextBox _text;

        public LogWindow(string title, LogBuffer buffer, Icon icon)
        {
            _buffer = buffer;
            Text = title + " - Console";
            Icon = icon;
            Size = new Size(1100, 600);
            StartPosition = FormStartPosition.CenterScreen;
            _text = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Dock = DockStyle.Fill,
                BackColor = Color.Black,
                ForeColor = Color.Gainsboro,
                Font = new Font("Consolas", 9.5f),
                MaxLength = 0,
            };
            Controls.Add(_text);
            // Subscribe before taking the snapshot, so no line falls between the two; lines that
            // arrive before the window has a handle are queued and appended once it exists.
            _buffer.LineAdded += OnLine;
            _text.Text = string.Join(Environment.NewLine, _buffer.Snapshot()) + Environment.NewLine;
        }

        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _pending =
            new System.Collections.Concurrent.ConcurrentQueue<string>();

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            BeginInvoke((Action)DrainPending);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ScrollToEnd();
        }

        private void OnLine(string line)
        {
            if (IsDisposed) return;
            _pending.Enqueue(line);
            if (!IsHandleCreated) return;
            try { BeginInvoke((Action)DrainPending); } catch (InvalidOperationException) { }
        }

        private void DrainPending()
        {
            while (_pending.TryDequeue(out var line)) Append(line);
        }

        private void Append(string line)
        {
            if (_text.TextLength > MaxChars) _text.Text = _text.Text.Substring(_text.TextLength - MaxChars / 2);
            _text.AppendText(line + Environment.NewLine);
        }

        private void ScrollToEnd()
        {
            _text.SelectionStart = _text.TextLength;
            _text.ScrollToCaret();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
            _buffer.LineAdded -= OnLine;
            base.OnFormClosing(e);
        }
    }
}
