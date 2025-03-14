using System;
using Scada.AddIn.Contracts;
using Scada.AddIn.Contracts.Variable;
using Scada.AddIn.Contracts.AlarmMessageList;
using System.Linq;
using System.Timers;
using Scada.AddIn.Contracts.MetadataSynchronizer;
using Scada.AddIn.Contracts.MessageControl;
using Scada.AddIn.Contracts.Function;
using System.Runtime.CompilerServices;

namespace CausationAlarmCollection
{
    [AddInExtension("Causation Alarm Collection", "Collect the alarm which caused the machine to enter into an alarm state.", DefaultStartMode = DefaultStartupModes.Auto)]
    public class ProjectServiceExtension : IProjectServiceExtension
    {
        #region IProjectServiceExtension implementation

        #region Declarations

        IProject _project = null;
        IOnlineVariableContainer varUpdates = null;
        IOnlineVariableContainer addinVars = null;

        // STOP STATES --- 2-Stopped | 7-Stopping | 8-Aborting | 9-Aborted
        // RESET STATES --- 1-Clearing | 3-Starting | 15-Resetting
        // SUSPEND STATES --- 5-Suspended | 13-Suspending | 14-Unsuspending
        // HOLDING STATES --- 10-Holding | 11-Held | 12-Unholding
        // UNKNOWN STATES --- 4-Idle | 16-Completing | 17-Complete
        internal readonly int[] alarmingStates = new int[] { 2, 7, 8, 9, 1, 3, 15, 5, 13, 14, 10, 11, 12, 4, 16, 17 };
        // RUN STATE --- 6-Execute
        internal readonly int[] runningStates = new int[] { 6 };

        internal bool alarmLatch = false;   // latch to prevent alarm overwriting
        internal bool alarmActive = false;  // cause alarm status (alarm in zenon)
        internal bool alarmRequest = false; // is addin looking for an alarm?
        internal string alarmText = string.Empty; // causation alarm text (dynamic)
        internal int activeAlarmCount = 0;  // number of active alarms in alarm class
        internal bool alarmCaught = false;    // set via aml update

        internal bool appUpdate = false;    // triggers every time the project is updated
        internal Timer activateTimer;  // startup timer specifically to get alarms on startup

        #endregion

        public void Start(IProject context, IBehavior behavior)
        {
            try
            {
                _project = context;
                varUpdates = _project.OnlineVariableContainerCollection["CausationVarUpdates"];
                if (varUpdates == null) { varUpdates = _project.OnlineVariableContainerCollection.Create("CausationVarUpdates"); }
                varUpdates.AddVariable("PLC_PackML_State");
                varUpdates.AddVariable("Addin_CausationAlarm_Text");
                varUpdates.AddVariable("Addin_CausationAlarm_Active");
                varUpdates.AddVariable("ActiveAlarmClasses[0]");
                varUpdates.Changed += Variable_Update;
                varUpdates.Activate();

                // addin vars have to be in an online collection otherwise they don't report properly
                addinVars = _project.OnlineVariableContainerCollection["CausationAlarmVars"];
                if (addinVars == null) { addinVars = _project.OnlineVariableContainerCollection.Create("CausationAlarmVars"); }
                addinVars.AddVariable("Addin_CausationAlarm");
                addinVars.AddVariable("Addin_CausationAlarm_Active");
                addinVars.AddVariable("Addin_CausationAlarm_Latch");
                addinVars.Activate();

                // subscribe to aml entries
                _project.AlarmMessageList.AlarmEntryReceived += AML_EntryReceived;
                _project.AlarmMessageList.AlarmEntryCleared += AML_EntryCleared;

                appUpdate = true;   // set flag to check for alarms
                WaitForZenon(8);     // send to timer delay function
            }
            #region catch
            catch (Exception ex)
            {
                _project.Parent.Parent.WriteLogEntry(
                    Scada.AddIn.Contracts.Application.MessageLevel.Error,
                    $"Error while starting the Causation Alarm Collection Addin: {ex}",
                    _project.Name.ToString()
                    );
                Nullify();
            }
            #endregion
        }

        public void Stop()
        {   // clear everything on stop
            varUpdates.Deactivate();
            addinVars.Deactivate();
            _project = null;
        }

        private void Variable_Update(object sender, Scada.AddIn.Contracts.Variable.ChangedEventArgs e)
        {   // triggers on PLC_PackML_State, Addin_CausationAlarm_Text, Addin_CausationAlarm_Active
            try
            {
                UpdateVariables();
                if (e.Variable.Name == "PLC_PackML_State")
                {   // check packml for alarm state
                    if (IsPackMLAlarming() && !alarmRequest && !alarmLatch && !alarmActive)
                    { _project.VariableCollection["Addin_CausationAlarm_Active"].SetValue(0, true); }
                    else if (!IsPackMLAlarming() && (alarmRequest || alarmLatch || alarmActive))
                    { _project.VariableCollection["Addin_CausationAlarm_Active"].SetValue(0, false); }
                }
                else if (e.Variable.Name == "Addin_CausationAlarm_Active" || e.Variable.Name == "Addin_CausationAlarm_Text" || e.Variable.Name == "ActiveAlarmClasses[0]")
                {   // activate alarm if all parameters meet requirements
                    if (IsPackMLAlarming() && !alarmLatch && !alarmActive && alarmRequest && !string.IsNullOrWhiteSpace(alarmText) && (activeAlarmCount != 0 || alarmCaught))
                    {
                        _project.VariableCollection["Addin_CausationAlarm"].SetValue(0, true);
                        _project.VariableCollection["Addin_CausationAlarm_Latch"].SetValue(0, true);
                    }
                    // if packml is not alarming && (alarm text has content || dynamic alarm true|| alarm latch true || alarm request true) && no active alarms
                    else if (!IsPackMLAlarming() && (alarmActive || alarmLatch || alarmRequest)) // && (!alarmCaught && activeAlarmCount == 0))
                    { Nullify(); }
                }
            }
            #region catch
            catch (Exception ex)
            {
                _project.Parent.Parent.WriteLogEntry(
                   Scada.AddIn.Contracts.Application.MessageLevel.Error,
                   $"Error during variable update in Causation Alarm Collection Addin: {ex}",
                   _project.Name.ToString()
                   );
                Nullify();
            }
            #endregion
        }

        private void AML_EntryReceived(object sender, AlarmEntryReceivedEventArgs e)
        {   // triggers on ALL aml received
            try
            {
                if (Scada.AddIn.Contracts.AlarmMessageList.ChangedEventArgs.Empty != e)
                {
                    UpdateVariables();
                    IAlarmEntry activeEntry = e.Item;
                    int entryClass = activeEntry.ClassIndex;
                    string entryText = activeEntry.Text;

                    if (entryClass == 1 && !alarmLatch && !string.IsNullOrWhiteSpace(entryText) && !alarmActive && activeAlarmCount == 0)
                    {
                        _project.VariableCollection["Addin_CausationAlarm_Text"].SetValue(0, entryText);
                        activeAlarmCount += 1;
                        alarmCaught = true;
                    }
                }
            }
            #region catch
            catch (Exception ex)
            {
                _project.Parent.Parent.WriteLogEntry(
                    Scada.AddIn.Contracts.Application.MessageLevel.Error,
                    $"Error when AML entry received in Causation Alarm Collection Addin: {ex}",
                    _project.Name.ToString()
                    );
                Nullify();
            }
            #endregion
        }

        private void AML_EntryCleared(object sender, AlarmEntryClearedEventArgs e)
        {   // triggers on ALL aml clears
            try
            {
                if (Scada.AddIn.Contracts.AlarmMessageList.ChangedEventArgs.Empty != e)
                {
                    UpdateVariables();
                    IAlarmEntry activeEntry = e.Item;
                    int entryClass = activeEntry.ClassIndex;
                    string entryText = activeEntry.Text;
                    string entryVariable = activeEntry.VariableName;

                    UpdateVariables();
                    // check if machine is stopped before addin was live
                    int zenonAlarms = int.Parse(_project.VariableCollection["ActiveAlarmClasses[0]"].GetValue(0).ToString());

                    if (entryText == alarmText && entryVariable == "Addin_CausationAlarm" && entryClass == 1 && !IsPackMLAlarming())
                    { 
                        _project.VariableCollection["Addin_CausationAlarm_Text"].SetValue(0, ""); 
                    }
                    else if (entryText == alarmText && entryVariable == "Addin_CausationAlarm" && entryClass == 1 && IsPackMLAlarming() && zenonAlarms != 0)
                    {
                        appUpdate = true;   // set flag to check for alarms
                        WaitForZenon(3);     // send to timer delay function
                    }
                }
            }
            #region catch
            catch (Exception ex)
            {
                _project.Parent.Parent.WriteLogEntry(
                    Scada.AddIn.Contracts.Application.MessageLevel.Error,
                    $"Error when AML entry received in Causation Alarm Collection Addin: {ex}",
                    _project.Name.ToString()
                    );
                Nullify();
            }
            #endregion
        }

        private void Nullify()
        {   // reset button
            _project.VariableCollection["Addin_CausationAlarm"].SetValue(0, false);
            //  _project.VariableCollection["Addin_CausationAlarm_Text"].SetValue(0, "");
            _project.VariableCollection["Addin_CausationAlarm_Latch"].SetValue(0, false);
            _project.VariableCollection["Addin_CausationAlarm_Active"].SetValue(0, false);
            //  _project.VariableCollection["ActiveAlarmClasses[0]"].SetValue(0, 0);
            UpdateVariables();
        }

        private bool BoolParse(string input)
        {   // parse int for bool
            try
            {
                int tmp = int.Parse(input);
                if (tmp == 1) { return true; }
                else { return false; }
            }
            #region catch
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
            #endregion
        }

        private bool IsPackMLAlarming()
        {   // updates the packml variable in the addin
            try
            {
                int packState = int.Parse(_project.VariableCollection["PLC_PackML_State"].GetValue(0).ToString());
                if (alarmingStates.Contains(packState)) { return true; }    // PackML is in an alarm or stop state
                else if (runningStates.Contains(packState)) { return false; }   // PackML is running, clear held alarm
                else { return false; }
            }
            #region catch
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
            #endregion
        }

        private void UpdateVariables()
        {   // update all variables in the addin (minus packml)
            try
            {
                alarmLatch = BoolParse(_project.VariableCollection["Addin_CausationAlarm_Latch"].GetValue(0).ToString());
                alarmRequest = BoolParse(_project.VariableCollection["Addin_CausationAlarm_Active"].GetValue(0).ToString());
                alarmActive = BoolParse(_project.VariableCollection["Addin_CausationAlarm"].GetValue(0).ToString());
                alarmText = _project.VariableCollection["Addin_CausationAlarm_Text"].GetValue(0).ToString();

                int tmp = int.Parse(_project.VariableCollection["ActiveAlarmClasses[0]"].GetValue(0).ToString());
                if (!alarmCaught || (alarmCaught && tmp != 0))
                { 
                    activeAlarmCount = tmp;
                    alarmCaught = false;
                }
            }
            #region catch
            catch (Exception ex)
            {
                _project.Parent.Parent.WriteLogEntry(
                    Scada.AddIn.Contracts.Application.MessageLevel.Error,
                    $"Error while updating variables in the Causation Alarm Collection Addin: {ex}",
                    _project.Name.ToString()
                    );
                Nullify();
            }
            #endregion
        }

        private void WaitForZenon(int timeInSeconds)
        {
            try
            {
                if (activateTimer == null || !activateTimer.Enabled)
                {
                    activateTimer = new Timer(timeInSeconds*1000);
                    activateTimer.Elapsed += CheckAlarmStatus;
                    activateTimer.Start();
                }
            }
            #region catch
            catch (Exception ex)
            {
                _project.Parent.Parent.WriteLogEntry(
                    Scada.AddIn.Contracts.Application.MessageLevel.Error,
                    $"Error while checking alarm status variables in the Causation Alarm Collection Addin: {ex}",
                    _project.Name.ToString()
                    );
                Nullify();
            }
            #endregion
        }

        private void CheckAlarmStatus(object sender, ElapsedEventArgs e)
        {
            try
            {
                UpdateVariables();
                // check if machine is stopped before addin was live
                int zenonAlarms = int.Parse(_project.VariableCollection["ActiveAlarmClasses[0]"].GetValue(0).ToString());
                if ((IsPackMLAlarming() || zenonAlarms != 0) && appUpdate)
                {
                    var active_aml = _project.AlarmMessageList.GetAlarmEntryCollection("*");
                    if (active_aml.Count > 0)
                    {
                        _project.VariableCollection["Addin_CausationAlarm_Text"].SetValue(0, active_aml.First().Text);
                        _project.VariableCollection["Addin_CausationAlarm_Latch"].SetValue(0, true);
                        _project.VariableCollection["Addin_CausationAlarm"].SetValue(0, true);
                    }
                }
            }
            #region catch
            catch (Exception ex)
            {
                _project.Parent.Parent.WriteLogEntry(
                    Scada.AddIn.Contracts.Application.MessageLevel.Error,
                    $"Error while checking alarm status variables in the Causation Alarm Collection Addin: {ex}",
                    _project.Name.ToString()
                    );
                Nullify();
            }
            #endregion
            finally
            {
                activateTimer.Stop();
                appUpdate = false;      // set to indicate that addin has updated
            }
        }
        #endregion
    }
}