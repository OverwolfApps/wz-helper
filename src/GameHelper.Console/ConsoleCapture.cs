using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GameHelper.ConsoleHost
{
    /// <summary>The last N output lines, for the console window to show on open and follow live.</summary>
    internal sealed class LogBuffer
    {
        private readonly int _max;
        private readonly Queue<string> _lines = new Queue<string>();
        private readonly object _gate = new object();

        /// <summary>Raised (on the writing thread) for every new line.</summary>
        public event Action<string> LineAdded;

        public LogBuffer(int max) { _max = max; }

        public void Add(string line)
        {
            lock (_gate)
            {
                _lines.Enqueue(line);
                while (_lines.Count > _max) _lines.Dequeue();
            }
            LineAdded?.Invoke(line);
        }

        public string[] Snapshot() { lock (_gate) return _lines.ToArray(); }
    }

    /// <summary>Writes through to the original stream and copies complete lines into a <see cref="LogBuffer"/>.</summary>
    internal sealed class TeeWriter : TextWriter
    {
        private readonly TextWriter _inner;
        private readonly LogBuffer _buffer;
        private readonly StringBuilder _line = new StringBuilder();

        public TeeWriter(TextWriter inner, LogBuffer buffer) { _inner = inner; _buffer = buffer; }

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            lock (_line)
            {
                try { _inner.Write(value); } catch (IOException) { /* no console attached */ }
                if (value == '\n') { _buffer.Add(_line.ToString().TrimEnd('\r')); _line.Clear(); }
                else _line.Append(value);
            }
        }

        public override void Write(string value)
        {
            if (value == null) return;
            foreach (var c in value) Write(c);
        }

        public override void WriteLine(string value) { Write(value); Write('\n'); }

        public override void Flush() { try { _inner.Flush(); } catch (IOException) { } }
    }

    /// <summary>Lets the WinExe print to the terminal it was started from (command-line modes).</summary>
    internal static class ConsoleAttach
    {
        [DllImport("kernel32.dll")] private static extern bool AttachConsole(int processId);

        public static void ToParent()
        {
            if (!AttachConsole(-1)) return;
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
        }
    }
}
