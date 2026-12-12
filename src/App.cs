using System;
using System.Threading;
using System.Windows;

namespace FocusTodo
{
    public static class App
    {
        const string MutexName = "FocusTodo_SingleInstance_v1";
        public const string ShowEventName = "FocusTodo_ShowWindow_v1";

        [STAThread]
        public static void Main()
        {
            bool created;
            using (Mutex mutex = new Mutex(true, MutexName, out created))
            {
                if (!created)
                {
                    // 已经有一个在跑（可能缩在托盘里）：叫它把窗口显示出来，然后自己退出
                    try
                    {
                        using (EventWaitHandle ev = EventWaitHandle.OpenExisting(ShowEventName))
                        {
                            ev.Set();
                        }
                    }
                    catch { }
                    return;
                }

                Store store = new Store();
                store.Load();

                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;

                MainWindow window = new MainWindow(store);
                window.AttachSecondInstanceSignal(app);

                app.Run(window);

                GC.KeepAlive(mutex);
            }
        }
    }
}
