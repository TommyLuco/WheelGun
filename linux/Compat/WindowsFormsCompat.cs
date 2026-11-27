using System;
using System.Globalization;
using System.Threading;

namespace System.Windows.Forms
{
    /// <summary>Minimal stand-in for WinForms types referenced by the core (non-UI) code.</summary>
    public class Cursor
    {
        public static Cursor Current { get; set; } = new Cursor();
    }

    public static class Cursors
    {
        public static Cursor WaitCursor { get; } = new Cursor();
        public static Cursor Default { get; } = new Cursor();
    }

    public enum DialogResult
    {
        None,
        OK,
        Cancel,
        Yes,
        No,
    }

    public static class MessageBox
    {
        public static DialogResult Show(string text)
        {
            Console.Error.WriteLine(text);
            return DialogResult.OK;
        }

        public static DialogResult Show(string text, string caption)
        {
            Console.Error.WriteLine($"{caption}: {text}");
            return DialogResult.OK;
        }

        public static DialogResult Show(string text, string caption, MessageBoxButtons buttons)
        {
            Console.Error.WriteLine($"{caption}: {text}");
            return DialogResult.OK;
        }

        public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            Console.Error.WriteLine($"{caption}: {text}");
            return DialogResult.OK;
        }
    }

    public enum MessageBoxButtons
    {
        OK,
        OKCancel,
        YesNo,
    }

    public enum MessageBoxIcon
    {
        None,
        Error,
        Warning,
        Information,
        Question,
    }

    public static class Application
    {
        public static string ExecutablePath => Environment.ProcessPath ?? "crewchief";
        public static string StartupPath => AppContext.BaseDirectory;

        public static void DoEvents()
        {
            Thread.Sleep(1);
        }

        public static void Run()
        {
        }
    }

    public static class SystemInformation
    {
        public static string UserName => Environment.UserName;
        public static string UserDomainName => Environment.MachineName;
    }
}
