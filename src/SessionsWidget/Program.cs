using TaskbarWidget;

namespace SessionsWidget;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        new SessionsApp().Start();
        Widget.Run();
    }
}
