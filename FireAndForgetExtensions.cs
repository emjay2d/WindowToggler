using System;
using System.Threading.Tasks;

namespace WindowToggler
{
    public static class FireAndForgetExtensions
    {
        public static void FireAndForget(this Task task)
        {
            if (task == null) return;
            task.ContinueWith(t =>
            {
                if (t.Exception != null)
                {
                    Console.WriteLine($"Unhandled exception in fire-and-forget task: {t.Exception}");
                }
            }, TaskScheduler.Default);
        }
    }
}