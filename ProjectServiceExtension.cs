using System;
using Scada.AddIn.Contracts;
using Scada.AddIn.Contracts.Variable;
using Scada.AddIn.Contracts.AlarmMessageList;
using System.Linq;

namespace CausationAlarmCollection
{
    [AddInExtension("Causation Alarm Collection", "Collect the alarm which caused the machine to enter into an alarm state.", DefaultStartMode = DefaultStartupModes.Auto)]
    public class ProjectServiceExtension : IProjectServiceExtension
    {
        #region IProjectServiceExtension implementation

        IProject _project = null;
        IOnlineVariableContainer alarms = null;
        IOnlineVariableContainer addinVars = null;

        // STOP STATES --- 2-Stopped | 7-Stopping | 8-Aborting | 9-Aborted
        // RESET STATES --- 1-Clearing | 3-Starting | 15-Resetting
        // SUSPEND STATES --- 5-Suspended | 13-Suspending | 14-Unsuspending
        // HOLDING STATES --- 10-Holding | 11-Held | 12-Unholding
        // UNKNOWN STATES --- 4-Idle | 16-Completing | 17-Complete
        internal readonly int[] alarmingStates = new int[] { 2, 7, 8, 9, 1, 3, 15, 5, 13, 14, 10, 11, 12, 4, 16, 17 };
        // RUN STATE --- 6-Execute
        internal readonly int[] runningStates = new int[] { 6 };

        internal bool alarmLatch = false;
        internal bool alarmActive = false;

        internal readonly int intGetValue = 0;
        internal readonly int stringGetValue = 0;
        internal readonly int booleanGetValue = 0;

        internal readonly string pml = "PLC_PackML_State";

        public void Start(IProject context, IBehavior behavior)
        {
            try
            {
                _project = context;
                alarms = _project.OnlineVariableContainerCollection["AlarmCauses"];
                if (alarms == null) { alarms = _project.OnlineVariableContainerCollection.Create("AlarmCauses"); }
                alarms.AddVariable(pml);
                alarms.Changed += Variables_Changed;
                alarms.Activate();

                // addin vars have to be in an online collection otherwise they don't report properly
                addinVars = _project.OnlineVariableContainerCollection["CausationAlarmVars"];
                if (addinVars == null) { addinVars = _project.OnlineVariableContainerCollection.Create("CausationAlarmVars"); }
                addinVars.AddVariable("Addin_CausationAlarm");
                addinVars.AddVariable("Addin_CausationAlarm_Active");
                addinVars.AddVariable("Addin_CausationAlarm_Latch");
                addinVars.AddVariable("Addin_CausationAlarm_Text");
                addinVars.Activate();

                // get current values in case of refresh while alarm is active
                alarmLatch = BoolParse(_project.VariableCollection["Addin_CausationAlarm_Latch"].GetValue(booleanGetValue).ToString());
                alarmActive = BoolParse(_project.VariableCollection["Addin_CausationAlarm_Active"].GetValue(booleanGetValue).ToString());

                _project.AlarmMessageList.AlarmEntryReceived += AML_EntryReceived;
            }
            catch (Exception ex)
            {
                _project.Parent.Parent.WriteLogEntry(
                    Scada.AddIn.Contracts.Application.MessageLevel.Error,
                    $"Error while starting the Causation Alarm Collection Addin: {ex}",
                    _project.Name.ToString()
                    );
                Nullify();
            }
        }

        public void Stop()
        {   // clear everything on stop
            alarms.Deactivate();
            addinVars.Deactivate();
            _project.AlarmMessageList.AlarmEntryReceived -= AML_EntryReceived;
            _project = null;
        }

        private void Variables_Changed(object sender, Scada.AddIn.Contracts.Variable.ChangedEventArgs e)
        {
            try
            {
                // alarm latch catches the first alarm
                // alarm active is the flag to trigger alarm capture (packml or alarm active class)
                if (e.Variable.Name == pml)
                {
                    alarmLatch = BoolParse(_project.VariableCollection["Addin_CausationAlarm_Latch"].GetValue(booleanGetValue).ToString());
                    alarmActive = BoolParse(_project.VariableCollection["Addin_CausationAlarm_Active"].GetValue(booleanGetValue).ToString());
                    int value = int.Parse(e.Variable.GetValue(intGetValue).ToString());
                    if (IsPackMLAlarming() && !alarmLatch)
                    { _project.VariableCollection["Addin_CausationAlarm_Active"].SetValue(0, true); }
                    else if ((!IsPackMLAlarming() && alarmLatch) || (!IsPackMLAlarming() && !alarmLatch && alarmActive))
                    { Nullify(); }  // reset all variables
                }
            }
            catch (Exception ex)
            {
                _project.Parent.Parent.WriteLogEntry(
                   Scada.AddIn.Contracts.Application.MessageLevel.Error,
                   $"Error during variable update in Causation Alarm Collection Addin: {ex}",
                   _project.Name.ToString()
                   );
                Nullify();
            }
        }

        private void AML_EntryReceived(object sender, Scada.AddIn.Contracts.AlarmMessageList.AlarmEntryReceivedEventArgs e)
        {
            try
            {
                if (AlarmEntryReceivedEventArgs.Empty != e)
                {
                    IAlarmEntry activeEntry = e.Item;
                    int activeClass = activeEntry.ClassIndex;
                    string alarm_Text = activeEntry.Text;
                    alarmLatch = BoolParse(_project.VariableCollection["Addin_CausationAlarm_Latch"].GetValue(booleanGetValue).ToString());
                    alarmActive = BoolParse(_project.VariableCollection["Addin_CausationAlarm_Active"].GetValue(booleanGetValue).ToString());
                    bool currentAlarm = BoolParse(_project.VariableCollection["Addin_CausationAlarm"].GetValue(booleanGetValue).ToString());
                    string currentText = _project.VariableCollection["Addin_CausationAlarm_Text"].GetValue(stringGetValue).ToString();

                    // alarm class in zenon is 1
                    // alarm latch catches the first alarm
                    // alarm active is the flag to trigger alarm capture (packml or alarm active class)
                    if (activeClass == 1 && !alarmLatch && alarmActive && !string.IsNullOrWhiteSpace(alarm_Text) && !currentAlarm && currentText != alarm_Text)
                    {
                        _project.VariableCollection["Addin_CausationAlarm_Text"].SetValue(0, alarm_Text);
                        _project.VariableCollection["Addin_CausationAlarm"].SetValue(0, true);
                        _project.VariableCollection["Addin_CausationAlarm_Latch"].SetValue(0, true);
                    }
                }
            }
            catch (Exception ex)
            {
                _project.Parent.Parent.WriteLogEntry(
                    Scada.AddIn.Contracts.Application.MessageLevel.Error,
                    $"Error when AML entry received in Causation Alarm Collection Addin: {ex}",
                    _project.Name.ToString()
                    );
                Nullify();
            }
        }

        private void Nullify()
        {
            _project.VariableCollection["Addin_CausationAlarm"].SetValue(0, false);
            _project.VariableCollection["Addin_CausationAlarm_Text"].SetValue(0, "");
            _project.VariableCollection["Addin_CausationAlarm_Latch"].SetValue(0, false);
            _project.VariableCollection["Addin_CausationAlarm_Active"].SetValue(0, false);
        }

        private bool BoolParse(string input)
        {
            try
            {
                int tmp = int.Parse(input);
                if (tmp == 1) { return true; }
                else { return false; }
            }
            catch (Exception ex)
            {
                _project.Parent.Parent.WriteLogEntry(
                    Scada.AddIn.Contracts.Application.MessageLevel.Error,
                    $"Error while parsing boolean variable ({input}) in Causation Alarm Collection Addin: {ex}",
                    _project.Name.ToString()
                    );
                Nullify();
                return false;
            }
        }

        private bool IsPackMLAlarming()
        {
            try
            {
                int packState = int.Parse(_project.VariableCollection[pml].GetValue(intGetValue).ToString());
                if (alarmingStates.Contains(packState)) { return true; }    // PackML is in an alarm or stop state
                else if (runningStates.Contains(packState)) { return false; }   // PackML is running, clear held alarm
                else { return false; }
            }
            catch (Exception ex)
            {
                _project.Parent.Parent.WriteLogEntry(
                    Scada.AddIn.Contracts.Application.MessageLevel.Error,
                    $"Error while parsing PackML State in Causation Alarm Collection Addin: {ex}",
                    _project.Name.ToString()
                    );
                Nullify();
                return false;
            }
        }

        #endregion
    }
}