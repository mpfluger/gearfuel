using System.Runtime.InteropServices;
using System.Security;
using System.Text.RegularExpressions;

namespace Gearfuel;

/// <summary>
/// Windows' own notifications (toasts), sent under the app ID on Gearfuel's Start menu shortcut, which the installer
/// creates. Reached through WinRT's COM interfaces directly, rather than the Windows SDK's projection, which would
/// make Gearfuel's download several times larger.
/// </summary>
static unsafe partial class Toasts
{
    const string AppId = "velopack.Gearfuel";

    /// <summary>A banner that goes away by itself, then waits in the notification center, with Windows' default sound.</summary>
    public static string Banner(string title, string text, bool reminderSound = false) => $"""
        <toast>
          <visual><binding template="ToastGeneric">{Lines(title, text)}</binding></visual>
          {(reminderSound ? """<audio src="ms-winsoundevent:Notification.Reminder"/>""" : "")}
        </toast>
        """;

    /// <summary>
    /// A reminder, which stays on screen until dismissed or snoozed, with Windows' own Snooze and Dismiss buttons, as
    /// Calendar's reminders have. Do Not Disturb lets reminders through unless they're turned off in its settings.
    /// </summary>
    public static string Reminder(string title, string text) => $"""
        <toast scenario="reminder">
          <visual><binding template="ToastGeneric">{Lines(title, text)}</binding></visual>
          <actions>
            <input id="snoozeTime" type="selection" defaultInput="15">
              <selection id="5" content="5 minutes"/>
              <selection id="15" content="15 minutes"/>
              <selection id="30" content="30 minutes"/>
            </input>
            <action activationType="system" arguments="snooze" hint-inputId="snoozeTime" content=""/>
            <action activationType="system" arguments="dismiss" content=""/>
          </actions>
        </toast>
        """;

    // A notification's lines: the title, then its text, if any; an empty line would show as a blank one.
    static string Lines(string title, string text) =>
        $"<text>{Escape(title)}</text>" + (text.Length > 0 ? $"<text>{Escape(text)}</text>" : "");

    static string Escape(string text) => SecurityElement.Escape(text);

    [GeneratedRegex(@">\s+<")]
    private static partial Regex Whitespace();

    /// <summary>Shows a notification; false if Windows wouldn't, e.g. with no shortcut carrying Gearfuel's app ID.</summary>
    public static bool Show(string xml)
    {
        // Spacing between elements: a reminder with it, Windows keeps but never shows.
        xml = Whitespace().Replace(xml.Trim(), "><");
        nint manager = 0, notifier = 0, document = 0, documentIo = 0, xmlDocument = 0, factory = 0, toast = 0;
        try
        {
            manager = Factory("Windows.UI.Notifications.ToastNotificationManager", IToastNotificationManagerStatics);
            using (var appId = new HString(AppId))
                Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Method(manager, 7))(manager, appId.Handle, &notifier)); // CreateToastNotifierWithId

            using (var className = new HString("Windows.Data.Xml.Dom.XmlDocument"))
                Check(RoActivateInstance(className.Handle, out document));
            Check(Marshal.QueryInterface(document, IXmlDocumentIO, out documentIo));
            using (var content = new HString(xml))
                Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Method(documentIo, 6))(documentIo, content.Handle)); // LoadXml
            Check(Marshal.QueryInterface(document, IXmlDocument, out xmlDocument));

            factory = Factory("Windows.UI.Notifications.ToastNotification", IToastNotificationFactory);
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Method(factory, 6))(factory, xmlDocument, &toast)); // CreateToastNotification
            Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Method(notifier, 6))(notifier, toast)); // Show
            return true;
        }
        catch (Exception e)
        {
            Diagnostics.Report($"Couldn't show a notification: {e.Message}");
            return false;
        }
        finally
        {
            foreach (var pointer in (ReadOnlySpan<nint>)[toast, factory, xmlDocument, documentIo, document, notifier, manager])
                if (pointer != 0) Marshal.Release(pointer);
        }
    }

    static readonly Guid IToastNotificationManagerStatics = new("50AC103F-D235-4598-BBEF-98FE4D1A3AD4");
    static readonly Guid IToastNotificationFactory = new("04124B20-82C6-4229-B109-FD9ED4662B53");
    static readonly Guid IXmlDocument = new("F7F3A506-1E87-42D6-BCFB-B8C809FA5494");
    static readonly Guid IXmlDocumentIO = new("6CD0E74E-EE65-4489-9EBF-CA43E87BA637");

    static nint Factory(string className, Guid iid)
    {
        using var name = new HString(className);
        Check(RoGetActivationFactory(name.Handle, iid, out var factory));
        return factory;
    }

    // A WinRT interface's methods, after IUnknown's 3 and IInspectable's 3.
    static nint Method(nint instance, int slot) => (*(nint**)instance)[slot];

    static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    readonly struct HString : IDisposable
    {
        public readonly nint Handle;

        public HString(string text) => Check(WindowsCreateString(text, (uint)text.Length, out Handle));

        public void Dispose() => _ = WindowsDeleteString(Handle);
    }

    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WindowsCreateString(string text, uint length, out nint hstring);

    [LibraryImport("combase.dll")]
    private static partial int WindowsDeleteString(nint hstring);

    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(nint className, in Guid iid, out nint factory);

    [LibraryImport("combase.dll")]
    private static partial int RoActivateInstance(nint className, out nint instance);
}
