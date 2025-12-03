using System;

using System.Diagnostics;

using System.Runtime.InteropServices;

using System.Windows.Forms;

using System.Security.Principal;

using System.Runtime.Versioning;

using System.Reflection;



namespace WindowToggler

{

    [SupportedOSPlatform("windows")]

    internal static class Program

    {

        [DllImport("kernel32.dll")]

        private static extern bool AllocConsole();



        [DllImport("kernel32.dll")]

        private static extern IntPtr GetConsoleWindow();



        [STAThread]

        private static void Main()

        {

            if (!OperatingSystem.IsWindows()) return;



            // Check if running as admin

            bool isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);



            if (!isAdmin)

            {

                // Relaunch as admin

                var processInfo = new ProcessStartInfo

                {

                    UseShellExecute = true,

                    WorkingDirectory = Environment.CurrentDirectory,

                    FileName = Assembly.GetExecutingAssembly().Location,

                    Verb = "runas"

                };



                try

                {

                    Process.Start(processInfo);

                }

                catch

                {

                    // User denied UAC or other error

                    MessageBox.Show("Elevation required but denied. App will exit.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);

                    return;

                }



                // Exit the current instance

                Environment.Exit(0);

            }



            // Proceed with normal startup as admin

            AllocConsole();

            IntPtr consoleHandle = GetConsoleWindow();

            NativeMethods.ShowWindow(consoleHandle, NativeMethods.SW_SHOW);

            Console.Title = "TrayAppConsole";



            // Global exception handlers

            AppDomain.CurrentDomain.UnhandledException += (sender, e) =>

            {

                Console.WriteLine($"Unhandled exception: {e.ExceptionObject}");

            };



            Application.ThreadException += (sender, e) =>

            {

                Console.WriteLine($"Thread exception: {e.Exception}");

            };



            Application.EnableVisualStyles();

            Application.SetCompatibleTextRenderingDefault(false);

            Application.Run(new MainForm(consoleHandle));

        }

    }

}