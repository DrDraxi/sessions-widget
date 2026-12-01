using TaskbarWidget;

namespace ClaudeWidget;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        new ClaudeApp().Start();
        Widget.Run();
    }
}
