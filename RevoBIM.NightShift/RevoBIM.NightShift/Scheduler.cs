using System;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using RevoBIM.Tools.NightShift;

namespace RevoBIM.NightShift
{
    /// <summary>
    /// Each shift is a task of its own in Windows Task Scheduler, in the folder "RevoBIM Night Shift", so nothing of the app has to be
    /// running to wait for the time. The tasks run as the user, signed in, with no extra rights.
    /// </summary>
    internal static class Scheduler
    {
        internal const string Folder = "RevoBIM Night Shift";
        private const int CreateOrUpdate = 6, InteractiveToken = 3;

        private static dynamic Root()
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            service.Connect();
            return service.GetFolder("\\");
        }

        /// <summary>Makes the task agree with the shift: there when it is on and has a time to come, gone when not. Returns what went wrong, or "".</summary>
        internal static string Put(NsShift shift)
        {
            try
            {
                if (shift.Next(DateTime.Now) == null || shift.Problem().Length > 0) return Remove(shift.Id);
                dynamic root = Root(), folder;
                try { folder = root.GetFolder(Folder); }
                catch (Exception) { folder = root.CreateFolder(Folder, null); }
                string user = WindowsIdentity.GetCurrent().Name;
                folder.RegisterTask(shift.Id, Xml(shift, typeof(Scheduler).Assembly.Location, user, DateTime.Now), CreateOrUpdate, user, null, InteractiveToken, null);
                return "";
            }
            catch (Exception error) { return error.Message; }
        }

        internal static string Remove(string id)
        {
            try
            {
                dynamic folder = Root().GetFolder(Folder);
                folder.DeleteTask(id, 0);
                return "";
            }
            catch (Exception error) { return Missing(error) ? "" : error.Message; }
        }

        // Last night's result window may still be open when the next run is due. Runs that overlap wait their turn (Runner).
        private const string Together = "<MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>";

        /// <summary>Whether a missed run may still be waiting to be caught up: making its task again would lose that run.</summary>
        internal static bool Waiting(NsShift shift)
        {
            if (!shift.CatchUp) return false;
            try
            {
                dynamic task = Root().GetFolder(Folder).GetTask(shift.Id);
                return (bool)task.Enabled && ((string)task.Xml).Contains(Together);
            }
            catch (Exception) { return false; }
        }

        /// <summary>Whether Windows has the task, and when it will next run it.</summary>
        internal static bool Has(string id, out DateTime next)
        {
            next = DateTime.MinValue;
            try
            {
                dynamic task = Root().GetFolder(Folder).GetTask(id);
                next = (DateTime)task.NextRunTime;
                return (bool)task.Enabled;
            }
            catch (Exception) { return false; }
        }

        /// <summary>For the uninstaller: every task, and the folder. The shifts themselves are kept.</summary>
        internal static void Clear()
        {
            try
            {
                dynamic root = Root(), tasks = root.GetFolder(Folder).GetTasks(1);
                for (int index = (int)tasks.Count; index >= 1; index--) Remove((string)tasks.Item(index).Name);
                root.DeleteFolder(Folder, 0);
            }
            catch (Exception) { }
        }

        private static bool Missing(Exception error) { return error is System.IO.FileNotFoundException || error is System.IO.DirectoryNotFoundException || error is COMException com && (com.ErrorCode == unchecked((int)0x80070002) || com.ErrorCode == unchecked((int)0x80070003)); }

        internal static string Xml(NsShift shift, string exe, string user, DateTime now)
        {
            string Safe(string text) { return SecurityElement.Escape(text); }
            string Flag(bool value) { return value ? "true" : "false"; }
            // Its first time, so one set up after today's time does not count as missed today.
            string start = (shift.Next(now) ?? now).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture), trigger;
            switch (shift.Repeat)
            {
                case NsShift.Once: trigger = "<TimeTrigger><StartBoundary>" + start + "</StartBoundary><Enabled>true</Enabled></TimeTrigger>"; break;
                case NsShift.Daily: trigger = Calendar(start, "<ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>"); break;
                case NsShift.Monthly:
                    trigger = Calendar(start, "<ScheduleByMonth><DaysOfMonth><Day>" + (shift.DayOfMonth > 28 ? "Last" : shift.DayOfMonth.ToString(CultureInfo.InvariantCulture)) + "</Day></DaysOfMonth><Months>" +
                                              string.Concat(Enumerable.Range(1, 12).Select(month => "<" + CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(month) + " />")) + "</Months></ScheduleByMonth>");
                    break;
                default:
                    trigger = Calendar(start, "<ScheduleByWeek><WeeksInterval>1</WeeksInterval><DaysOfWeek>" +
                                              string.Concat(Enumerable.Range(0, 7).Where(day => (shift.Days & 1 << day) != 0).Select(day => "<" + (DayOfWeek)day + " />")) + "</DaysOfWeek></ScheduleByWeek>");
                    break;
            }
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                   "<RegistrationInfo><Author>RevoBIM Night Shift</Author><Description>" + Safe(shift.Name + ". " + shift.When() + ". Change it in the RevoBIM Night Shift app.") + "</Description></RegistrationInfo>" +
                   "<Triggers>" + trigger + "</Triggers>" +
                   "<Principals><Principal id=\"Author\"><UserId>" + Safe(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>" +
                   "<Settings>" + Together + "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                   "<AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>" + Flag(shift.CatchUp) + "</StartWhenAvailable><RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>" +
                   "<IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden>" +
                   "<RunOnlyIfIdle>false</RunOnlyIfIdle><WakeToRun>" + Flag(shift.Wake) + "</WakeToRun><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>5</Priority></Settings>" +
                   "<Actions Context=\"Author\"><Exec><Command>" + Safe(exe) + "</Command><Arguments>--run " + shift.Id + "</Arguments></Exec></Actions></Task>";
        }

        private static string Calendar(string start, string schedule) { return "<CalendarTrigger><StartBoundary>" + start + "</StartBoundary><Enabled>true</Enabled>" + schedule + "</CalendarTrigger>"; }
    }
}
