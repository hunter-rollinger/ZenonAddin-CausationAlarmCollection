using System;
using Scada.AddIn.Contracts;
using Scada.AddIn.Contracts.Variable;
using Scada.AddIn.Contracts.AlarmMessageList;

namespace CausationAlarmCollection
{
    [AddInExtension("Causation Alarm Collection", "Collect the alarm which caused the machine to enter into an alarm state.")]
    public class ProjectServiceExtension : IProjectServiceExtension
    {
        #region IProjectServiceExtension implementation

        IProject _project = null;
        bool alarmActive = false;
        bool alarmLatch = false;
        IOnlineVariableContainer alarms = null;

        public void Start(IProject context, IBehavior behavior)
        {
            if (alarms == null)
            {
                alarms = _project.OnlineVariableContainerCollection.Create("State_Vars");
            }
            alarms.AddVariable("PLC_PackML_State");
            alarms.AddVariable("AlarmReceived");
            alarms.Changed += Variables_Changed;
            alarms.Activate();

            alarmLatch = false;
            _project = context;
            _project.AlarmMessageList.AlarmEntryReceived += AlarmMesageList_EntryReceived;
        }

        public void Stop()
        {   // clear everything on stop
            _project.AlarmMessageList.AlarmEntryReceived -= AlarmMesageList_EntryReceived;
            _project = null;
            alarmLatch = false;
        }

        private void Variables_Changed(object sender, Scada.AddIn.Contracts.Variable.ChangedEventArgs e)
        {
            string name = e.Variable.Name;
            // alarm latch catches the first alarm
            // alarm active is the flag to trigger alarm capture (packml or alarm active class)

            /* PACK_ML VERSION - If Pack_ML state matches, record causation. */
            // if (name == "PLC_PackML_State")
            // {
            //     Int32.TryParse(e.Variable.GetValue(0).ToString(), out int value);
            //     // 2-Stopped | 7-Stopping | 8-Aborting | 9-Aborted
            //     if ((value == 2 || value == 7 || value == 8 || value == 9) && !alarmLatch)
            //     { alarmActive = true; }
            //     else if (!(value == 2 || value == 7 || value == 8 || value == 9) && alarmLatch)
            //     { nullify(); }  // reset all variables
            // }
            /*---------------------------------------------------------------*/

            /* ALARM STATUS VERSION - If ANY active alarms, record causation. */
            if (name == "AlarmReceived")
            {
                Int32.TryParse(e.Variable.GetValue(0).ToString(), out int value);
                if (value != 0 && !alarmLatch)
                { alarmActive = true; }
                else if (value == 0 && alarmLatch)
                { nullify(); }  // reset all variables
            }
            /*----------------------------------------------------------------*/
        }

        private void AlarmMesageList_EntryReceived(object sender, Scada.AddIn.Contracts.AlarmMessageList.AlarmEntryReceivedEventArgs e)
        {
            if (AlarmEntryReceivedEventArgs.Empty != e)
            {
                IAlarmEntry activeEntry = e.Item;
                int activeClass = activeEntry.ClassIndex;
                string alarm_Text = activeEntry.Text;

                // alarm class in zenon is 1
                // alarm latch catches the first alarm
                // alarm active is the flag to trigger alarm capture (packml or alarm active class)
                if (activeClass == 1 && !alarmLatch && alarmActive)
                {
                    alarmLatch = true;
                    _project.VariableCollection["Addin_CausationAlarm_Text"].SetValue(0, alarm_Text);
                    _project.VariableCollection["Addin_CausationAlarm"].SetValue(0, true);
                }
            }
        }

        private void nullify()
        {
            alarmActive = false;
            alarmLatch = false;
            _project.VariableCollection["Addin_CausationAlarm_Text"].SetValue(0, "");
            _project.VariableCollection["Addin_CausationAlarm"].SetValue(0, false);
        }

        #endregion
    }
}