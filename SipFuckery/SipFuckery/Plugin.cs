using System.Diagnostics;
using BepInEx;
using BepInEx.Logging;
using BepInEx.NET.Common;
using BepInExResoniteShim;
using System.Net;
using System.Reflection;
using Awwdio;
using BepInEx.Configuration;
using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;
using HarmonyLib;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.SIP;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;
using BepisResoniteWrapper;
using Concentus.Enums;
using AudioOutput = FrooxEngine.AudioOutput;

namespace SipFuckery;

[ResonitePlugin(PluginMetadata.GUID, PluginMetadata.NAME, PluginMetadata.VERSION, PluginMetadata.AUTHORS, PluginMetadata.REPOSITORY_URL)]
[BepInDependency(BepInExResoniteShim.PluginMetadata.GUID, BepInDependency.DependencyFlags.HardDependency)]
public class Plugin : BasePlugin
{
    internal static new ManualLogSource Log = null!;

    private static ConfigEntry<string> _username;
    private static ConfigEntry<string> _password;
    private static ConfigEntry<string> _server;
    private static ConfigEntry<int> _port;

    private static ConfigEntry<bool> _generateConfig;

    public override void Load()
    {
        Log = base.Log;

        _username = Config.Bind("General", "Username", "user", "Username for the SIP account.");
        _password = Config.Bind("General", "Password", "password", "Password for the SIP account.");
        _server = Config.Bind("General", "Server", "sip.example.com", "SIP server address.");
        _port = Config.Bind("General", "Port", 5060, "SIP server port.");

        _generateConfig = Config.Bind("General", "Show Server Config UI", true, "Show Server Config UI");

        Config.Bind("General", "Spawn SIPPhone", default(dummy), new ConfigDescription("Spawns the SIPPhone", null, SpawnPhoneWorld));

        ResoniteHooks.OnEngineReady += () => DevCreateNewForm.AddAction("Editor", "SIP Phone (Mod)", SpawnPhone);

        Log.LogInfo($"Plugin {PluginMetadata.GUID} is loaded!");
    }

    private static void SpawnPhoneWorld() => Engine.Current.WorldManager.FocusedWorld.RunSynchronously(() => SpawnPhone(Engine.Current.WorldManager.FocusedWorld.AddSlot("Sip Phone (Mod)")));
    private static void SpawnPhone(Slot slot)
    {
        _ = new SipPhoneWizard(slot)
        {
            Server = _server.Value,
            Username = _username.Value,
            Password = _password.Value,
            Port = _port.Value
        };
    }

    public class SipPhoneWizard
    {
        public readonly Slot Slot;
        public Softphone Phone;

        private readonly string[] _emergencyNumbers = new string[]
        {
            "911",
            "933",
            "1911",
            "9911",
            "91911"
        };

        public string Server
        {
            get => _serverField?.TargetString ?? _server.Value;
            internal init => _serverField?.TargetString = value;
        }
        public string Username
        {
            get => _usernameField?.TargetString ?? _username.Value;
            internal init => _usernameField?.TargetString = value;
        }
        public string Password
        {
            get => _passwordField?.TargetString ?? _password.Value;
            internal init => _passwordField?.TargetString = value;
        }
        public int Port
        {
            get => int.TryParse(_portField?.TargetString, out int result) ? result : _port.Value;
            internal init => _portField?.TargetString = value.ToString();
        }
        public float Volume
        {
            get => _volumeSlider?.Value.Value ?? 0.1f;
            internal set => _volumeSlider?.Value.Value = value;
        }
        public int Gate
        {
            get => _gateSlider?.Value.Value ?? 0;
            internal set => _gateSlider?.Value.Value = value;
        }

        private TextField _serverField;
        private TextField _usernameField;
        private TextField _passwordField;
        private TextField _portField;
        internal Button RegisterBtn;
        private TextField _dialNumberField;
        private Text _statusText;
        private Text _callStateText;
        private Button _dialButton;
        private Button _answerButton;
        private Button _hangupButton;
        private Slider<float> _volumeSlider;
        private Text _volumeText;
        private Slider<int> _gateSlider;
        private Text _gateText;

        public bool Muted;

        public AudioListener ResoAudioListener;
        public Listener ResoListener
        {
            get
            {
                if (ResoAudioListener == null) return null;

                return field ??= AccessTools.Property(typeof(AudioListener), "NativeListener").GetValue(ResoAudioListener) as Listener;
            }
        }

        public AudioOutput ResoAudioOutput;
        public AudioOutput ResoAudioOutputDtmf;

        public OpusStream<MonoSample> ResoStream;
        public OpusStream<MonoSample> ResoStreamDtmf;

        public bool IsDisposed;

        public SipPhoneWizard(Slot slot)
        {
            Slot = slot;

            SetupUi(slot);

            slot.PositionInFrontOfUser(float3.Backward);
            slot.DestroyWhenUserLeaves(slot.LocalUser);

            slot.OnPrepareDestroy += _ => Cleanup();

            Phone = new Softphone(this);

            Phone.CallStateChanged += OnCallStateChanged;
            Phone.IncomingCall += OnIncomingCall;

            SetupAudio(slot);

            StartUpdate();
        }

        private void SetupAudio(Slot slot)
        {
            Slot outp = slot.AddSlot("Audio Output");
            Slot inp = slot.AddSlot("Audio Input");
            Slot dtmf = outp.AddSlot("DTMF");

            outp.GlobalScale = float3.One;
            inp.GlobalScale = float3.One;

            ResoAudioListener = inp.AttachComponent<AudioListener>();
            ResoAudioListener.TargetOutput.Value = AudioListener.ListenerTarget.StreamingCamera;

            ResoAudioOutput = outp.AttachComponent<AudioOutput>();
            ResoAudioOutput.Volume.Value = 1f;
            ResoAudioOutput.DopplerLevel.Value = 0f;
            ResoAudioOutput.MinDistance.Value = 1f;
            ResoAudioOutput.MaxDistance.Value = 2f;
            ResoAudioOutput.AudioTypeGroup.Value = AudioTypeGroup.Voice;

            ResoAudioOutputDtmf = dtmf.AttachComponent<AudioOutput>();
            ResoAudioOutputDtmf.Volume.Value = 1f;
            ResoAudioOutputDtmf.DopplerLevel.Value = 0f;
            ResoAudioOutputDtmf.MinDistance.Value = 1f;
            ResoAudioOutputDtmf.MaxDistance.Value = 2f;
            ResoAudioOutputDtmf.AudioTypeGroup.Value = AudioTypeGroup.Voice;

            const string streamName = "SIP-Instance-Audio";
            ResoStream = CommonAvatarBuilder.GetStreamOrAdd<OpusStream<MonoSample>>(ResoAudioOutput.LocalUser, streamName, out bool _);

            ResoAudioOutput.Source.Target = ResoStream;
            ResoAudioOutput.ExcludedListeners.Add(ResoAudioListener);

            const string streamNameDtmf = "SIP-Instance-Audio-DTMF";
            ResoStreamDtmf = CommonAvatarBuilder.GetStreamOrAdd<OpusStream<MonoSample>>(ResoAudioOutput.LocalUser, streamNameDtmf, out bool _);

            ResoAudioOutputDtmf.Source.Target = ResoStreamDtmf;
            ResoAudioOutputDtmf.ExcludedListeners.Add(ResoAudioListener);

            ResoAudioOutput.Volume.OverrideForUser(ResoAudioOutput.LocalUser, 0.1f);
            _volumeSlider.Value.DriveFrom(ResoAudioOutput.Volume).WriteBack.Value = true;
            ResoAudioOutputDtmf.Volume.DriveFrom(_volumeSlider.Value).WriteBack.Value = true;

            ValueTextFormatDriver<float> format = _volumeText.Slot.AttachComponent<ValueTextFormatDriver<float>>();
            format.Source.Target = _volumeSlider.Value;
            format.Format.Value = "{0:0.00}";
            format.Text.Target = _volumeText.Content;

            ValueTextFormatDriver<int> format2 = _gateText.Slot.AttachComponent<ValueTextFormatDriver<int>>();
            format2.Source.Target = _gateSlider.Value;
            format2.Format.Value = "{0}";
            format2.Text.Target = _gateText.Content;
        }

        private void OnIncomingCall(object sender, EventArgs e)
        {
            UpdateStatus("Incoming Call", colorX.Green);
        }

        private void OnCallStateChanged(object sender, CallStateChangedArgs e)
        {
            Log.LogInfo($"Call state changed: {e.State}");

            UpdateTextValue(_callStateText, e.State.ToString());

            switch (e.State)
            {
                case CallState.Idle:
                    UpdateStatus("Idle", colorX.Gray);
                    break;

                case CallState.Dialing:
                    UpdateStatus("Dialing...", colorX.Yellow);
                    break;

                case CallState.Ringing:
                    UpdateStatus("Incoming Call", colorX.Green);
                    break;

                case CallState.InCall:
                    UpdateStatus("Call Active", colorX.Green);
                    break;

                case CallState.LocalHeld:
                    UpdateStatus("On Hold", colorX.Orange);
                    break;

                case CallState.Ending:
                    UpdateStatus("Ending Call", colorX.Red);
                    break;
            }

            UpdateButtonStates();
        }

        private void Cleanup()
        {
            if (ResoStream != null && !ResoStream.IsRemoved)
            {
                ResoStream.Destroy();
                ResoStream = null;
            }

            if (Phone != null)
            {
                Phone.Kill();
                Phone = null;
            }

            IsDisposed = true;
        }

        private void SetupUi(Slot slot)
        {
            UIBuilder ui = RadiantUI_Panel.SetupPanel(slot, $"SIP Phone", new float2(800f, 1400f));
            slot.LocalScale *= 0.0006f;
            RadiantUI_Constants.SetupEditorStyle(ui);

            ui.VerticalLayout();

            ui.Spacer(10f);

            if (_generateConfig.Value)
            {
                SetupServerConfigUi(ui);

                ui.Spacer(15f);
            }

            SetupDialpadUi(ui);

            ui.Spacer(15f);

            SetupCallControlUi(ui);

            ui.Spacer(15f);

            SetupStatusUi(ui);
        }

        private void SetupServerConfigUi(UIBuilder ui)
        {
            ui.PushStyle();
            ui.Style.Height = 36f;
            ui.Text("<b>Server Configuration</b>", alignment: Alignment.MiddleCenter);
            ui.PopStyle();

            ui.PushStyle();

            ui.Style.Height = 32f;
            ui.Text("SIP Server:");
            _serverField = ui.TextField("sip.example.com");
            _serverField.Text.Size.Value = 24f;

            ui.Text("Username:");
            _usernameField = ui.TextField("user");
            _usernameField.Text.Size.Value = 24f;

            ui.Text("Password:");
            _passwordField = ui.TextField("password");
            _passwordField.Text.MaskPattern.Value = "*";
            _passwordField.Text.Size.Value = 24f;

            ui.Text("Port:");
            _portField = ui.TextField("5060");
            _portField.Text.Size.Value = 24f;

            RegisterBtn = ui.Button("Register");
            RegisterBtn.SyncButtonPressed(_ => Phone.TryRegister());

            ui.PopStyle();
        }

        private void SetupDialpadUi(UIBuilder ui)
        {
            ui.Style.Height = 36f;
            ui.Text("<b>Phone Number</b>", alignment: Alignment.MiddleCenter);

            ui.Style.Height = 60f;
            _dialNumberField = ui.TextField(parseRTF: false);
            _dialNumberField.Text.Size.Value = 32f;
            _dialNumberField.Text.HorizontalAlign.Value = TextHorizontalAlignment.Center;

            ui.Spacer(10f);

            ui.Style.Height = -1f;
            ui.GridLayout(new float2(250f, 105f), new float2(8f, 8f));

            CreateDialButton(ui, '1', "");
            CreateDialButton(ui, '2', "ABC");
            CreateDialButton(ui, '3', "DEF");

            CreateDialButton(ui, '4', "GHI");
            CreateDialButton(ui, '5', "JKL");
            CreateDialButton(ui, '6', "MNO");

            CreateDialButton(ui, '7', "PQRS");
            CreateDialButton(ui, '8', "TUV");
            CreateDialButton(ui, '9', "WXYZ");

            CreateDialButton(ui, '*', "");
            CreateDialButton(ui, '0', "+");
            CreateDialButton(ui, '#', "");

            ui.NestOut();

            ui.Spacer(10f);

            ui.HorizontalLayout(8f);
            ui.Style.Height = 60f;
            ui.Style.FlexibleWidth = 1f;

            Button backspaceBtn = ui.Button("<b>⌫ Backspace</b>");
            backspaceBtn.SyncButtonPressed(_ =>
            {
                if (_dialNumberField != null && !string.IsNullOrEmpty(_dialNumberField.TargetString))
                {
                    string current = _dialNumberField.TargetString;
                    _dialNumberField.TargetString = current[..Math.Max(0, current.Length - 1)];
                }
            });
            backspaceBtn.BaseColor.Value = new colorX(0.5f, 0.3f, 0.1f);

            Button clearBtn = ui.Button("<b>Clear</b>");
            clearBtn.SyncButtonPressed(_ => _dialNumberField?.TargetString = "");
            clearBtn.BaseColor.Value = new colorX(0.6f, 0.2f, 0.2f);

            ui.NestOut();
        }

        private void CreateDialButton(UIBuilder ui, char digit, string letters)
        {
            string buttonText = $"<b>{digit}</b>";
            if (!string.IsNullOrEmpty(letters))
            {
                buttonText += $"\n{letters}";
            }

            Button button = ui.Button(buttonText);
            button.SyncButtonPressed(_ =>
            {
                if (Phone.CurrentCallState == CallState.InCall || Phone.CurrentCallState == CallState.LocalHeld)
                {
                    byte didx = (byte)(digit switch
                    {
                        '*' => 10,
                        '#' => 11,
                        _   => int.Parse(digit.ToString())
                    });

                    Phone.UserAgent.SendDtmf(didx);
                }
                else
                {
                    _dialNumberField?.TargetString += digit;
                }

                PlayDtmfLocally(digit);
            });

            button.BaseColor.Value = new colorX(0.15f, 0.15f, 0.25f);
        }

        private CircularBufferWriteState<MonoSample> _writeState;
        internal void PlayDtmfLocally(char ch)
        {
            short[] tone = Generate(ch, ResoStreamDtmf.EncodedSampleRate);

            ResoStreamDtmf.Write(tone.ToFloat().AsMonoBuffer(), ref _writeState);
        }

        private static readonly Dictionary<char, (int f1, int f2)> Map = new Dictionary<char, (int, int)>
        {
            ['1'] = (697, 1209),
            ['2'] = (697, 1336),
            ['3'] = (697, 1477),
            ['4'] = (770, 1209),
            ['5'] = (770, 1336),
            ['6'] = (770, 1477),
            ['7'] = (852, 1209),
            ['8'] = (852, 1336),
            ['9'] = (852, 1477),
            ['0'] = (941, 1336),
            ['*'] = (941, 1209),
            ['#'] = (941, 1477)
        };

        private static short[] Generate(char digit, int sampleRate = 8000, int durationMs = 100, double amplitude = 0.5)
        {
            if (!Map.TryGetValue(digit, out (int f1, int f2) value))
            {
                return Array.Empty<short>();
            }

            (int f1, int f2) = value;

            int samples = sampleRate * durationMs / 1000;
            short[] buffer = new short[samples];

            const double twoPi = 2.0 * Math.PI;

            for (int i = 0; i < samples; i++)
            {
                double t = (double)i / sampleRate;

                double sample = Math.Sin(twoPi * f1 * t) + Math.Sin(twoPi * f2 * t);

                sample *= amplitude * 0.5;

                buffer[i] = (short)(sample * short.MaxValue);
            }

            return buffer;
        }

        private void SetupCallControlUi(UIBuilder ui)
        {
            ui.Style.Height = 36f;
            ui.Text("<b>Call Control</b>", alignment: Alignment.MiddleCenter);

            ui.HorizontalLayout(8f);
            ui.Style.Height = 80f;
            ui.Style.FlexibleWidth = 1f;

            _dialButton = ui.Button("<b>📞 Dial</b>");
            _dialButton.SyncButtonPressed(OnDialClicked);
            _dialButton.BaseColor.Value = new colorX(0.2f, 0.6f, 0.3f);

            _answerButton = ui.Button("<b>✓ Answer</b>");
            _answerButton.SyncButtonPressed(OnAnswerClicked);
            _answerButton.BaseColor.Value = new colorX(0.3f, 0.7f, 0.3f);

            ui.NestOut();

            ui.Spacer(5f);

            ui.HorizontalLayout(8f);
            ui.Style.Height = 80f;
            ui.Style.FlexibleWidth = 1f;

            _hangupButton = ui.Button("<b>✕ Hang Up</b>");
            _hangupButton.SyncButtonPressed(OnHangupClicked);
            _hangupButton.BaseColor.Value = new colorX(0.8f, 0.2f, 0.2f);

            Button muteBtn = ui.Button("<b>🔇 Mute</b>");
            muteBtn.SyncButtonPressed(b =>
            {
                bool newMuted = !Muted;
                Muted = newMuted;
                b.RunSynchronously(() => { b.BaseColor.Value = newMuted ? colorX.Green : colorX.Red; }, true);
            });
            muteBtn.BaseColor.Value = colorX.Red;

            ui.NestOut();

            ui.Spacer(5f);
            ui.Style.Height = 36f;
            Button holdButton = ui.Button("<b>Hold</b>");
            holdButton.SyncButtonPressed(b =>
            {
                Phone?.ToggleHold();

                b.RunSynchronously(() => { b.BaseColor.Value = Phone.CurrentCallState == CallState.LocalHeld ? colorX.Red : colorX.Orange; }, true);
            });
            holdButton.BaseColor.Value = colorX.Orange;
        }

        private void SetupStatusUi(UIBuilder ui)
        {
            ui.Style.Height = 32f;
            ui.Spacer(5f);

            VerticalLayout layout = ui.VerticalLayout(4f, 32f, Alignment.TopCenter);
            layout.Slot.GetComponent<LayoutElement>().GetSyncMembers<Sync<float>>().Do(x => x.Value = 0f);
            layout.PaddingTop.Value = 0f;

            _statusText = ui.HorizontalElementWithLabel("Status:", 0.5f, () => ui.Text("Ready", alignment: Alignment.MiddleLeft));
            _statusText.Color.Value = RadiantUI_Constants.BUTTON_COLOR;

            _callStateText = ui.HorizontalElementWithLabel("Call State:", 0.5f, () => ui.Text("Idle", alignment: Alignment.MiddleLeft));
            _callStateText.Color.Value = RadiantUI_Constants.BUTTON_COLOR;

            _volumeSlider = ui.HorizontalElementWithLabel("Volume:", 0.5f, () => ui.Slider(32f, 1f));
            ui.NestInto(_volumeSlider.Slot);
            _volumeText = ui.Text("");
            _volumeText.Color.Value = RadiantUI_Constants.DarkLight.CYAN;
            ui.NestOut();

            _gateSlider = ui.HorizontalElementWithLabel("Gate:", 0.5f, () => ui.Slider(32f, 150, 0, 500, true));
            ui.NestInto(_gateSlider.Slot);
            _gateText = ui.Text("");
            _gateText.Color.Value = RadiantUI_Constants.DarkLight.GREEN;
            ui.NestOut();

            ui.NestOut();
        }

        private void OnDialClicked(Button b)
        {
            if (Phone == null)
            {
                UpdateStatus("Error: SIP Client not found", colorX.Red);
                return;
            }

            string number = _dialNumberField?.TargetString ?? "";
            if (string.IsNullOrWhiteSpace(number) || _emergencyNumbers.Contains(number))
            {
                UpdateStatus("Error: No number entered", colorX.Red);
                return;
            }

            _ = Phone.StartCall(number);

            UpdateStatus("Dialing...", colorX.Yellow);
            UpdateTextValue(_callStateText, "Dialing");
        }

        private void OnAnswerClicked(Button b)
        {
            if (Phone == null) return;

            _ = Phone.AnswerCall();

            UpdateStatus("Call Active", colorX.Green);
            UpdateTextValue(_callStateText, "Active");
        }

        private void OnHangupClicked(Button b)
        {
            if (Phone == null) return;

            Phone.Hangup();

            UpdateStatus("Call Ended", colorX.Gray);
            UpdateTextValue(_callStateText, "Idle");
        }

        private void UpdateStatus(string message, colorX textColor)
        {
            _statusText?.RunSynchronously(() =>
            {
                _statusText.Content.Value = message;
                _statusText.Color.Value = textColor;
                Log.LogInfo(message);
            }, true);
        }

        private static void UpdateTextValue(Text text, string value)
        {
            text?.RunSynchronously(() => { text.Content.Value = value; }, true);
        }

        private void StartUpdate()
        {
            _ = Task.Run(async () =>
            {
                while (!IsDisposed)
                {
                    try
                    {
                        UpdateButtonStates();

                        await Task.Delay(100);
                    }
                    catch (Exception e)
                    {
                        Log.LogError(e);
                    }
                }

                Log.LogInfo("Update loop exited");
            });
        }

        private void UpdateButtonStates()
        {
            if (Phone == null) return;

            CallState state = Phone.CurrentCallState;

            bool canDial = state == CallState.Idle;
            bool canAnswer = state == CallState.Ringing;
            bool canHangup = state == CallState.InCall || state == CallState.LocalHeld;

            if (_dialButton != null && _dialButton.Enabled != canDial)
                _dialButton.RunSynchronously(() => _dialButton.Enabled = canDial);

            if (_answerButton != null && _answerButton.Enabled != canAnswer)
                _answerButton.RunSynchronously(() => _answerButton.Enabled = canAnswer);

            if (_hangupButton != null && _hangupButton.Enabled != canHangup)
                _hangupButton.RunSynchronously(() => _hangupButton.Enabled = canHangup);
        }
    }

    public enum CallState
    {
        Idle,
        Dialing,
        Ringing,
        InCall,
        LocalHeld,
        RemoteHeld,
        Ending
    }

    public class CallStateChangedArgs : EventArgs
    {
        public CallState State { get; set; }
        public string Reason { get; set; }
    }

    public class Softphone
    {
        private readonly SipPhoneWizard _wizard;

        private readonly SIPTransport _transport;
        private SIPRegistrationUserAgent _registrationUserAgent;
        public SIPUserAgent UserAgent { get; }

        private SIPServerUserAgent _incomingCallAgent;

        internal VoIPMediaSession CurrentMediaSession;

        public CallState CurrentCallState { get; private set; } = CallState.Idle;

        public bool IsIncomingCall { get; private set; }

        public event EventHandler<CallStateChangedArgs> CallStateChanged;
        public event EventHandler<EventArgs> IncomingCall;

        public Softphone(SipPhoneWizard wizard)
        {
            _wizard = wizard;

            _transport = new SIPTransport();

            SIPUDPChannel udpChannel;
            try
            {
                udpChannel = new SIPUDPChannel(new IPEndPoint(IPAddress.Any, 5060));
            }
            catch (Exception e)
            {
                Log.LogWarning(e.Message);
                udpChannel = new SIPUDPChannel(new IPEndPoint(IPAddress.Any, 0));
            }

            SIPTCPChannel tcpChannel;
            try
            {
                tcpChannel = new SIPTCPChannel(new IPEndPoint(IPAddress.Any, 5060));
            }
            catch (Exception e)
            {
                Log.LogWarning(e.Message);
                tcpChannel = new SIPTCPChannel(new IPEndPoint(IPAddress.Any, 0));
            }

            _transport.AddSIPChannel(new List<SIPChannel> { udpChannel, tcpChannel });

            _transport.SIPTransportRequestReceived += SipTransportRequestReceived;

            UserAgent = new SIPUserAgent(_transport, null);
            UserAgent.OnIncomingCall += OnIncomingCall;
            UserAgent.OnCallHungup += OnCallHungup;
            UserAgent.OnDtmfTone += OnDtmfTone;
            UserAgent.RemotePutOnHold += RemotePutOnHold;
            UserAgent.RemoteTookOffHold += RemoteTookOffHold;

            wizard.Slot.RunInUpdates(1, TryRegister);

            Log.LogInfo("Softphone initialized");
        }

        private Task SipTransportRequestReceived(SIPEndPoint localSIPEndPoint, SIPEndPoint remoteEndPoint, SIPRequest sipRequest)
        {
            if (sipRequest.Method == SIPMethodsEnum.INFO)
            {
                Log.LogDebug("SIP " + sipRequest.Method + " request received but no processing has been set up for it, rejecting.");
                SIPResponse notAllowedResponse = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.MethodNotAllowed, null);
                return _transport.SendResponseAsync(notAllowedResponse);
            }

            if (sipRequest.Header.From != null && sipRequest.Header.From.FromTag != null && sipRequest.Header.To != null && sipRequest.Header.To.ToTag != null)
            {
                // This is an in-dialog request that will be handled directly by a user agent instance.
            }
            else if (sipRequest.Method == SIPMethodsEnum.INVITE)
            {
                if (OnIncomingCall(sipRequest)) return Task.CompletedTask;

                // All user agents were already on a call return a busy response.
                UASInviteTransaction uasTransaction = new UASInviteTransaction(_transport, sipRequest, null);
                SIPResponse busyResponse = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.BusyHere, null);
                uasTransaction.SendFinalResponse(busyResponse);
            }
            else
            {
                Log.LogDebug("SIP " + sipRequest.Method + " request received but no processing has been set up for it, rejecting.");
                SIPResponse notAllowedResponse = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.MethodNotAllowed, null);
                return _transport.SendResponseAsync(notAllowedResponse);
            }

            return Task.CompletedTask;
        }

        public void TryRegister()
        {
            if (_registrationUserAgent != null)
            {
                _registrationUserAgent.RegistrationSuccessful -= RegistrationSuccessful;
                _registrationUserAgent.RegistrationFailed -= RegistrationFailed;

                _registrationUserAgent.Stop();

                _registrationUserAgent = null;
            }

            _registrationUserAgent = new SIPRegistrationUserAgent(_transport, username: _wizard.Username, password: _wizard.Password, server: _wizard.Server, expiry: 300);

            _registrationUserAgent.RegistrationSuccessful += RegistrationSuccessful;
            _registrationUserAgent.RegistrationFailed += RegistrationFailed;

            _registrationUserAgent.Start();
        }

        private void RegistrationSuccessful(SIPURI uri, SIPResponse res)
        {
            Log.LogInfo("Registered to PBX: " + uri);
            _wizard.RegisterBtn?.RunSynchronously(() =>
            {
                var orig = _wizard.RegisterBtn.BaseColor.Value;
                _wizard.RegisterBtn.BaseColor.TweenTo(RadiantUI_Constants.Hero.GREEN * 2f, 0.2f);
                _wizard.RegisterBtn.RunInSeconds(0.2f, () => _wizard.RegisterBtn.BaseColor.TweenTo(orig, 0.2f));
            });
        }

        private void RegistrationFailed(SIPURI uri, SIPResponse res, string err)
        {
            Log.LogError("Registration failed: " + err);
            _wizard.RegisterBtn?.RunSynchronously(() =>
            {
                var orig = _wizard.RegisterBtn.BaseColor.Value;
                _wizard.RegisterBtn.BaseColor.TweenTo(RadiantUI_Constants.Hero.RED * 2f, 0.2f);
                _wizard.RegisterBtn.RunInSeconds(0.2f, () => _wizard.RegisterBtn.BaseColor.TweenTo(orig, 0.2f));
            });
        }

        private void SetState(CallState state, string reason)
        {
            if (CurrentCallState == state)
            {
                return;
            }

            CurrentCallState = state;

            Log.LogInfo($"Call state changed -> {CurrentCallState} ({reason})");

            CallStateChanged?.Invoke(this, new CallStateChangedArgs
            {
                State = state,
                Reason = reason
            });
        }

        private void OnIncomingCall(SIPUserAgent ua, SIPRequest req)
        {
            if (req.URI.User != _wizard.Username) return;
            if (req.URI.Scheme != SIPSchemesEnum.sip) return;

            OnIncomingCall(req);
        }

        private bool OnIncomingCall(SIPRequest request)
        {
            if (CurrentCallState == CallState.InCall) return false;

            Log.LogInfo("Incoming call received");

            IsIncomingCall = true;

            _incomingCallAgent = UserAgent.AcceptCall(request);

            SetState(CallState.Ringing, "Incoming call");

            IncomingCall?.Invoke(this, EventArgs.Empty);
            return true;
        }

        private void OnCallHungup(SIPDialogue dialogue)
        {
            Log.LogInfo("Call hung up");

            CleanupCall();

            SetState(CallState.Idle, "Remote hangup");
        }

        private void OnDtmfTone(byte tone, int duration)
        {
            char dtmf = tone switch
            {
                10 => '*',
                11 => '#',
                _  => char.Parse(tone.ToString())
            };

            _wizard.Muted = true;

            _wizard.PlayDtmfLocally(dtmf);

            Task.Run(async () =>
            {
                await Task.Delay(100);
                _wizard.Muted = false;
            });
        }

        public async Task StartCall(string destination)
        {
            try
            {
                if (CurrentCallState != CallState.Idle)
                {
                    return;
                }

                SetState(CallState.Dialing, "Starting outgoing call");

                string target = destination.Contains('@') ? destination : $"{destination}@{_wizard.Server}:{_wizard.Port}";

                CurrentMediaSession = CreateMediaSession();

                Log.LogInfo($"Calling {target}");

                bool result = await UserAgent.Call(target, _wizard.Username, _wizard.Password, CurrentMediaSession, 10);
                if (!result)
                {
                    throw new Exception("Call failed");
                }

                await CurrentMediaSession.Start();

                SetState(CallState.InCall, "Call established");
            }
            catch (Exception e)
            {
                Log.LogError($"StartCall failed: {e}");

                CleanupCall();

                SetState(CallState.Idle, e.Message);
            }
        }

        public async Task AnswerCall()
        {
            try
            {
                if (!IsIncomingCall)
                {
                    return;
                }

                Log.LogInfo("Answering incoming call");

                IsIncomingCall = false;

                CurrentMediaSession = CreateMediaSession();

                bool result = await UserAgent.Answer(_incomingCallAgent, CurrentMediaSession);
                if (!result)
                {
                    throw new Exception("Answer failed");
                }

                await CurrentMediaSession.Start();

                SetState(CallState.InCall, "Call answered");
            }
            catch (Exception e)
            {
                Log.LogError($"AnswerCall failed: {e}");

                CleanupCall();

                SetState(CallState.Idle, e.Message);
            }
        }

        public void Hangup()
        {
            try
            {
                if (CurrentCallState == CallState.Idle)
                {
                    return;
                }

                SetState(CallState.Ending, "Local hangup");

                UserAgent.Hangup();

                CleanupCall();

                SetState(CallState.Idle, "Call ended");
            }
            catch (Exception e)
            {
                Log.LogError($"Hangup failed: {e}");
            }
        }

        public void RemotePutOnHold()
        {
            UserAgent.PutOnHold();
            CurrentMediaSession.PutOnHold();

            CurrentMediaSession.AudioExtrasSource.SetSource(new AudioSourceOptions { AudioSource = AudioSourcesEnum.Music, MusicFile = Path.Combine(Assembly.GetExecutingAssembly().Location, "holdmusic.wav") });

            SetState(CallState.RemoteHeld, "Call placed on hold");
        }

        public void RemoteTookOffHold()
        {
            UserAgent.TakeOffHold();
            CurrentMediaSession.TakeOffHold();

            SetState(CallState.InCall, "Call resumed");
        }

        public void ToggleHold()
        {
            if (CurrentCallState == CallState.InCall)
            {
                UserAgent.PutOnHold();
                CurrentMediaSession.PutOnHold();

                CurrentMediaSession.AudioExtrasSource.SetSource(new AudioSourceOptions { AudioSource = AudioSourcesEnum.Music, MusicFile = Path.Combine(Assembly.GetExecutingAssembly().Location, "holdmusic.wav") });

                SetState(CallState.LocalHeld, "Call placed on hold");

                return;
            }

            if (CurrentCallState == CallState.LocalHeld)
            {
                UserAgent.TakeOffHold();
                CurrentMediaSession.TakeOffHold();

                SetState(CallState.InCall, "Call resumed");
            }
        }

        private VoIPMediaSession CreateMediaSession()
        {
            return new VoIPMediaSession(new MediaEndPoints
            {
                AudioSource = new ResoSource(_wizard, new AudioEncoder(false, true)),
                AudioSink = new ResoSink(_wizard, new AudioEncoder(false, true)),
            });
        }

        private void CleanupCall()
        {
            IsIncomingCall = false;

            VoIPMediaSession mediaSession = CurrentMediaSession;

            CurrentMediaSession = null;

            mediaSession?.Dispose();
        }

        public void Kill()
        {
            CleanupCall();

            _transport.SIPTransportRequestReceived -= SipTransportRequestReceived;
            UserAgent.OnIncomingCall -= OnIncomingCall;
            UserAgent.OnCallHungup -= OnCallHungup;
            UserAgent.OnDtmfTone -= OnDtmfTone;

            UserAgent.Dispose();
            _transport.Dispose();
        }
    }

    public class ResoSink : IAudioSink
    {
        private bool _isStarted;
        private bool _isPaused;
        private bool _isClosed;
        private readonly AudioEncoder _encoder;
        private readonly MediaFormatManager<AudioFormat> _audioFormatManager;
        private readonly SipPhoneWizard _wizard;

        private readonly OpusStream<MonoSample> _stream;

        private readonly Stopwatch _audioStopwatch = new Stopwatch();
        private double _audioAccumulator;

        private CircularBufferWriteState<MonoSample> _circularBufferWriteState;

        public event SourceErrorDelegate OnAudioSinkError;

        public ResoSink(SipPhoneWizard wizard, AudioEncoder encoder)
        {
            _wizard = wizard;
            _encoder = encoder;
            _encoder.SupportedFormats.Reverse();
            _audioFormatManager = new MediaFormatManager<AudioFormat>(_encoder.SupportedFormats);
            _stream = wizard.ResoStream;
        }

        public List<AudioFormat> GetAudioSinkFormats() => _audioFormatManager.GetSourceFormats();
        public void SetAudioSinkFormat(AudioFormat audioFormat) => _audioFormatManager.SetSelectedFormat(audioFormat);
        public void GotAudioRtp(IPEndPoint remoteEndPoint, uint ssrc, uint seqnum, uint timestamp, int payloadID, bool marker, byte[] payload) { }
        public void GotEncodedMediaFrame(EncodedAudioFrame encodedMediaFrame)
        {
            if (!_isStarted || _isPaused || _isClosed) return;

            double audioTickInterval = encodedMediaFrame.DurationMilliSeconds;

            double elapsed = _audioStopwatch.Elapsed.TotalMilliseconds;
            _audioStopwatch.Restart();
            _audioAccumulator += elapsed;

            float bufferFullness = (float)_stream.UnreadSamples / _stream.CurrentBufferSize;

            if (bufferFullness > 0.75f)
            {
                _audioAccumulator = Math.Min(_audioAccumulator, audioTickInterval);
            }

            if (_audioAccumulator > audioTickInterval * 4)
            {
                _audioAccumulator = audioTickInterval * 4;
            }

            if (_audioAccumulator < audioTickInterval) return;
            _audioAccumulator -= audioTickInterval;

            short[] pcm = _encoder.DecodeAudio(encodedMediaFrame.EncodedAudio, encodedMediaFrame.AudioFormat);

            bool hasAudio = false;

            foreach (short t in pcm)
            {
                if (t == 0) continue;
                hasAudio = true;
                break;
            }

            if (!hasAudio) return;

            pcm.ApplyNoiseGate(_wizard.Gate);

            int channelCount = Math.Max(1, encodedMediaFrame.AudioFormat.ChannelCount);
            int decodedSampleRate = encodedMediaFrame.DurationMilliSeconds > 0 ? (int)Math.Round((pcm.Length / (double)channelCount) * 1000d / encodedMediaFrame.DurationMilliSeconds) : encodedMediaFrame.AudioFormat.ClockRate;

            float[] mono = channelCount > 1 ? pcm.ToMono().ToFloat() : pcm.ToFloat();
            float[] resampled = mono.Resample(decodedSampleRate, 48000);

            if (resampled.Length > _stream.CurrentBufferSize - _stream.UnreadSamples) return;

            _stream.Write(resampled.AsMonoBuffer(), ref _circularBufferWriteState);
        }

        public void RestrictFormats(Func<AudioFormat, bool> filter) => _audioFormatManager.RestrictFormats(filter);

        public Task PauseAudioSink()
        {
            _isPaused = true;
            return Task.CompletedTask;
        }

        public Task ResumeAudioSink()
        {
            _isPaused = false;
            return Task.CompletedTask;
        }
        public Task StartAudioSink()
        {
            if (!_isStarted)
            {
                _isStarted = true;
            }

            return Task.CompletedTask;
        }
        public Task CloseAudioSink()
        {
            if (!_isClosed)
            {
                _isClosed = true;
            }

            return Task.CompletedTask;
        }
    }

    public class ResoSource : IAudioSource
    {
        private bool _isStarted;
        private bool _isPaused;
        private bool _isClosed;
        private readonly AudioEncoder _encoder;
        private readonly MediaFormatManager<AudioFormat> _audioFormatManager;
        private readonly SipPhoneWizard _wizard;

        public event EncodedSampleDelegate OnAudioSourceEncodedSample;
        public event Action<EncodedAudioFrame> OnAudioSourceEncodedFrameReady;
        public event RawAudioSampleDelegate OnAudioSourceRawSample;
        public event SourceErrorDelegate OnAudioSourceError;

        public ResoSource(SipPhoneWizard wizard, AudioEncoder encoder)
        {
            _wizard = wizard;
            _encoder = encoder;
            _encoder.SupportedFormats.Reverse();
            _audioFormatManager = new MediaFormatManager<AudioFormat>(_encoder.SupportedFormats);
        }

        private readonly List<short> _pcmBuffer = new List<short>();
        private const int OpusFrameSize = 960;
        private const int OpusSampleRate = 48000;

        private void SendAudio(object state)
        {
            try
            {
                if (_wizard.ResoListener == null || _isClosed || _isPaused || !_isStarted || _wizard.Muted)
                    return;

                ReadOnlySpan<float> audioBuffer = _wizard.ResoListener.CurrentBuffer;
                if (audioBuffer.IsEmpty)
                    return;

                int sourceRate = _wizard.ResoListener.Space.System.SampleRate;
                AudioFormat format = _audioFormatManager.SelectedFormat;

                short[] pcm = audioBuffer.ToArray().ToShort();
                _pcmBuffer.AddRange(pcm);

                const int stereoChunkSize = OpusFrameSize * 2;

                while (_pcmBuffer.Count >= stereoChunkSize)
                {
                    short[] stereoFrame = new short[stereoChunkSize];
                    _pcmBuffer.CopyTo(0, stereoFrame, 0, stereoChunkSize);
                    _pcmBuffer.RemoveRange(0, stereoChunkSize);

                    short[] mono = stereoFrame.ToMono();

                    short[] resampled = sourceRate != format.ClockRate ? mono.Resample(sourceRate, format.ClockRate) : mono;

                    int channelCount = format.ChannelCount > 0 ? format.ChannelCount : 1;
                    short[] final = channelCount == 2 ? resampled.ToStereo() : resampled;

                    byte[] encoded = _encoder.EncodeAudio(final, format);

                    int frameDurationMs = (int)Math.Round(OpusFrameSize * 1000.0 / OpusSampleRate);
                    uint rtpUnits = frameDurationMs.ToRtpUnits(format.RtpClockRate);

                    OnAudioSourceEncodedSample?.Invoke(rtpUnits, encoded);
                    OnAudioSourceEncodedFrameReady?.Invoke(new EncodedAudioFrame(-1, format, (uint)frameDurationMs, encoded));
                }
            }
            catch (Exception e)
            {
                Log.LogError($"Audio loop error: {e}");
            }
        }

        public Task PauseAudio()
        {
            _isPaused = true;
            return Task.CompletedTask;
        }

        public Task ResumeAudio()
        {
            _isPaused = false;
            return Task.CompletedTask;
        }
        public Task StartAudio()
        {
            if (!_isStarted)
            {
                _wizard.ResoListener.Space.System.RenderFinished += SendAudio;
                _isStarted = true;
            }

            return Task.CompletedTask;
        }

        public Task CloseAudio()
        {
            if (!_isClosed)
            {
                _wizard.ResoListener.Space.System.RenderFinished -= SendAudio;
                _isClosed = true;
            }

            return Task.CompletedTask;
        }

        public void RestrictFormats(Func<AudioFormat, bool> filter) => _audioFormatManager.RestrictFormats(filter);
        public List<AudioFormat> GetAudioSourceFormats() => _audioFormatManager.GetSourceFormats();
        public void SetAudioSourceFormat(AudioFormat audioFormat)
        {
            _audioFormatManager.SetSelectedFormat(audioFormat);
        }
        public void ExternalAudioSourceRawSample(AudioSamplingRatesEnum samplingRate, uint durationMilliseconds, short[] sample) => throw new NotImplementedException();

        public bool HasEncodedAudioSubscribers() => OnAudioSourceEncodedSample != null;

        public bool IsAudioSourcePaused() => _isPaused;
    }
}

public static class AudioExtensions
{
    public static void SyncButtonPressed(this Button btn, Action<Button> action)
    {
        btn.IsPressed.OnValueChange += v =>
        {
            if (v.Value) action(v.Parent as Button);
        };
    }

    // ---------------- FLOAT → SHORT ----------------
    extension(float[] input)
    {
        public short[] ToShort()
        {
            if (input == null || input.Length == 0)
            {
                return Array.Empty<short>();
            }

            short[] output = new short[input.Length];

            for (int i = 0; i < input.Length; i++)
            {
                float sample = input[i];

                if (sample > 1f) sample = 1f;
                if (sample < -1f) sample = -1f;

                output[i] = (short)(sample * 32767f);
            }

            return output;
        }
        public float[] ToMono()
        {
            if (input == null || input.Length == 0)
            {
                return Array.Empty<float>();
            }

            // Preserve already-mono or malformed buffers instead of dropping samples.
            if (input.Length < 2 || (input.Length & 1) == 1)
            {
                return (float[])input.Clone();
            }

            int monoLength = input.Length / 2;
            float[] mono = new float[monoLength];

            for (int i = 0; i < monoLength; i++)
            {
                float l = input[i * 2];
                float r = input[i * 2 + 1];

                mono[i] = (l + r) * 0.5f;
            }

            return mono;
        }
        public float[] ToStereo()
        {
            if (input == null || input.Length == 0)
            {
                return Array.Empty<float>();
            }

            float[] stereo = new float[input.Length * 2];

            for (int i = 0; i < input.Length; i++)
            {
                float s = input[i];

                stereo[i * 2] = s;
                stereo[i * 2 + 1] = s;
            }

            return stereo;
        }
        public float[] Resample(int sourceRate, int targetRate)
        {
            if (input == null || input.Length == 0 || sourceRate <= 0 || targetRate <= 0 || sourceRate == targetRate)
            {
                return input ?? Array.Empty<float>();
            }

            float ratio = (float)targetRate / sourceRate;
            int outputLength = (int)(input.Length * ratio);

            float[] output = new float[outputLength];

            for (int i = 0; i < outputLength; i++)
            {
                float srcIndex = i / ratio;

                int index = (int)srcIndex;
                float frac = srcIndex - index;

                float a = input[Math.Min(index, input.Length - 1)];
                float b = input[Math.Min(index + 1, input.Length - 1)];

                output[i] = a + (b - a) * frac;
            }

            return output;
        }
    }

    // ---------------- SHORT → FLOAT ----------------
    extension(short[] input)
    {
        public void ApplyNoiseGate(int threshold)
        {
            if (threshold <= 0 || input == null || input.Length == 0) return;

            long energy = 0;

            foreach (int s in input)
            {
                energy += (long)s * s;
            }

            float rms = MathF.Sqrt(energy / (float)input.Length);
            if (!(rms < threshold)) return;

            for (int i = 0; i < input.Length; i++)
            {
                input[i] = 0;
            }
        }

        public float[] ToFloat()
        {
            if (input == null || input.Length == 0)
            {
                return Array.Empty<float>();
            }

            float[] output = new float[input.Length];

            const float scale = 1f / 32768f;

            for (int i = 0; i < input.Length; i++)
            {
                output[i] = input[i] * scale;
            }

            return output;
        }
        public short[] ToMono()
        {
            if (input == null || input.Length == 0)
            {
                return Array.Empty<short>();
            }

            if (input.Length < 2 || (input.Length & 1) == 1)
            {
                short[] passthrough = new short[input.Length];
                Array.Copy(input, passthrough, input.Length);
                return passthrough;
            }

            short[] mono = new short[input.Length / 2];

            for (int i = 0; i < mono.Length; i++)
            {
                int l = input[i * 2];
                int r = input[i * 2 + 1];

                mono[i] = (short)((l + r) / 2);
            }

            return mono;
        }
        public short[] ToStereo()
        {
            if (input == null || input.Length == 0)
            {
                return Array.Empty<short>();
            }

            short[] stereo = new short[input.Length * 2];

            for (int i = 0; i < input.Length; i++)
            {
                short s = input[i];

                stereo[i * 2] = s;
                stereo[i * 2 + 1] = s;
            }

            return stereo;
        }
        public short[] Resample(int sourceRate, int targetRate)
        {
            if (input == null || input.Length == 0 || sourceRate <= 0 || targetRate <= 0 || sourceRate == targetRate)
            {
                return input ?? Array.Empty<short>();
            }

            float ratio = (float)targetRate / sourceRate;
            int outputLength = (int)(input.Length * ratio);

            short[] output = new short[outputLength];

            for (int i = 0; i < outputLength; i++)
            {
                float srcIndex = i / ratio;

                int index = (int)srcIndex;
                float frac = srcIndex - index;

                short a = input[Math.Min(index, input.Length - 1)];
                short b = input[Math.Min(index + 1, input.Length - 1)];

                float value = a + (b - a) * frac;

                output[i] = (short)value;
            }

            return output;
        }
    }
}