using Awwdio;
using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.UIX;
using HarmonyLib;
using AudioOutput = FrooxEngine.AudioOutput;

namespace SipFuckery;

public class SipPhoneWizard : IDisposable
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
        get => _serverField?.TargetString ?? Plugin.Server.Value;
        internal init => _serverField?.TargetString = value;
    }
    public string Username
    {
        get => _usernameField?.TargetString ?? Plugin.Username.Value;
        internal init => _usernameField?.TargetString = value;
    }
    public string Password
    {
        get => _passwordField?.TargetString ?? Plugin.Password.Value;
        internal init => _passwordField?.TargetString = value;
    }
    public int Port
    {
        get => int.TryParse(_portField?.TargetString, out int result) ? result : Plugin.Port.Value;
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
    public AudioOutput ResoAudioOutputRing;
    public AudioOutput ResoAudioOutputDial;
    public AudioOutput ResoAudioOutputDtmf;
    public AudioOutput ResoAudioOutputDtmf2;

    public OpusStream<MonoSample> ResoStream;

    public AudioClipPlayer Ring;
    public AudioClipPlayer Dial;
    public AudioClipPlayer Player;
    public AudioClipPlayer Player2;

    public StaticAudioClip RingClip;
    public StaticAudioClip DialClip;
    public SineWaveClip SineWaveClip;
    public SineWaveClip SineWaveClip2;

    public bool IsDisposed;

    public SipPhoneWizard(Slot slot)
    {
        Slot = slot;

        SetupUi(slot);

        slot.PositionInFrontOfUser(float3.Backward);
        slot.DestroyWhenUserLeaves(slot.LocalUser);

        slot.OnPrepareDestroy += _ => Dispose();

        Phone = new Softphone(this);
        Phone.CallStateChanged += OnCallStateChanged;
        
        SetupAudio(slot);

        Plugin.Ringtone.SettingChanged += (_, _) => RingClip?.RunSynchronously(() => RingClip.URL.Value = Plugin.Ringtone.Value);

        StartUpdate();
    }

    private void SetupAudio(Slot slot)
    {
        Slot outp = slot.AddSlot("Audio Output");
        Slot inp = slot.AddSlot("Audio Input");
        Slot dtmf = outp.AddSlot("DTMF");
        Slot ring = outp.AddSlot("Ring");
        Slot dial = outp.AddSlot("Dial");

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
        ResoAudioOutputDtmf.AudioTypeGroup.Value = AudioTypeGroup.SoundEffect;

        ResoAudioOutputDtmf2 = dtmf.AttachComponent<AudioOutput>();
        ResoAudioOutputDtmf2.Volume.Value = 1f;
        ResoAudioOutputDtmf2.DopplerLevel.Value = 0f;
        ResoAudioOutputDtmf2.MinDistance.Value = 1f;
        ResoAudioOutputDtmf2.MaxDistance.Value = 2f;
        ResoAudioOutputDtmf2.AudioTypeGroup.Value = AudioTypeGroup.SoundEffect;
        
        ResoAudioOutputRing = ring.AttachComponent<AudioOutput>();
        ResoAudioOutputRing.Volume.Value = 1f;
        ResoAudioOutputRing.DopplerLevel.Value = 0f;
        ResoAudioOutputRing.MinDistance.Value = 1f;
        ResoAudioOutputRing.MaxDistance.Value = 2f;
        ResoAudioOutputRing.AudioTypeGroup.Value = AudioTypeGroup.SoundEffect;
        
        ResoAudioOutputDial = dial.AttachComponent<AudioOutput>();
        ResoAudioOutputDial.Volume.Value = 1f;
        ResoAudioOutputDial.DopplerLevel.Value = 0f;
        ResoAudioOutputDial.MinDistance.Value = 1f;
        ResoAudioOutputDial.MaxDistance.Value = 2f;
        ResoAudioOutputDial.AudioTypeGroup.Value = AudioTypeGroup.SoundEffect;

        const string streamName = "SIP-Instance-Audio";
        ResoStream = CommonAvatarBuilder.GetStreamOrAdd<OpusStream<MonoSample>>(ResoAudioOutput.LocalUser, streamName, out bool _);

        ResoAudioOutput.Source.Target = ResoStream;
        ResoAudioOutput.ExcludedListeners.Add(ResoAudioListener);

        Player = dtmf.AttachComponent<AudioClipPlayer>();
        Player2 = dtmf.AttachComponent<AudioClipPlayer>();
        Ring = ring.AttachComponent<AudioClipPlayer>();
        Dial = dial.AttachComponent<AudioClipPlayer>();

        Player.Loop = true;
        Player2.Loop = true;
        Ring.Loop = true;
        Dial.Loop = true;

        SineWaveClip = dtmf.AttachComponent<SineWaveClip>();
        SineWaveClip2 = dtmf.AttachComponent<SineWaveClip>();

        Player.Clip.Target = SineWaveClip;
        Player2.Clip.Target = SineWaveClip2;

        RingClip =  ring.AttachComponent<StaticAudioClip>();
        RingClip.URL.Value = Plugin.Ringtone.Value;
        Ring.Clip.Target = RingClip;
        
        DialClip =  dial.AttachComponent<StaticAudioClip>();
        DialClip.URL.Value = new Uri("resdb:///fbc4e3059e24d1059fa803f4aa2acf08925d85557dfa660885c407b0cc36f452.ogg");
        Dial.Clip.Target = DialClip;

        ResoAudioOutputDtmf.Source.Target = Player;
        ResoAudioOutputDtmf2.Source.Target = Player2;
        ResoAudioOutputRing.Source.Target = Ring;
        ResoAudioOutputDial.Source.Target = Dial;

        ResoAudioOutputDtmf.ExcludedListeners.Add(ResoAudioListener);
        ResoAudioOutputDtmf2.ExcludedListeners.Add(ResoAudioListener);
        ResoAudioOutputRing.ExcludedListeners.Add(ResoAudioListener);
        ResoAudioOutputDial.ExcludedListeners.Add(ResoAudioListener);

        ResoAudioOutput.Volume.OverrideForUser(ResoAudioOutput.LocalUser, 0.5f);
        _volumeSlider.Value.DriveFrom(ResoAudioOutput.Volume).WriteBack.Value = true;
        ResoAudioOutputDtmf.Volume.DriveFrom(_volumeSlider.Value).WriteBack.Value = true;
        ResoAudioOutputDtmf2.Volume.DriveFrom(_volumeSlider.Value).WriteBack.Value = true;
        ResoAudioOutputRing.Volume.DriveFrom(_volumeSlider.Value).WriteBack.Value = true;
        ResoAudioOutputDial.Volume.DriveFrom(_volumeSlider.Value).WriteBack.Value = true;

        ValueTextFormatDriver<float> format = _volumeText.Slot.AttachComponent<ValueTextFormatDriver<float>>();
        format.Source.Target = _volumeSlider.Value;
        format.Format.Value = "{0:0.00}";
        format.Text.Target = _volumeText.Content;

        ValueTextFormatDriver<int> format2 = _gateText.Slot.AttachComponent<ValueTextFormatDriver<int>>();
        format2.Source.Target = _gateSlider.Value;
        format2.Format.Value = "{0}";
        format2.Text.Target = _gateText.Content;
    }

    private void OnCallStateChanged(object sender, CallStateChangedArgs e)
    {
        Plugin.Log.LogInfo($"Call state changed: {e.State}");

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

    private void SetupUi(Slot slot)
    {
        UIBuilder ui = RadiantUI_Panel.SetupPanel(slot, $"SIP Phone", new float2(800f, 1400f));
        slot.LocalScale *= 0.0006f;
        RadiantUI_Constants.SetupEditorStyle(ui);

        ui.VerticalLayout();

        ui.Spacer(10f);

        if (Plugin.GenerateConfig.Value)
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
        button.SyncButtonPressed(b =>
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

            PlayDtmfLocally(b, digit);
        });

        button.BaseColor.Value = new colorX(0.15f, 0.15f, 0.25f);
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

    internal void PlayDtmfLocally(Button btn, char ch)
    {
        if (!Map.TryGetValue(ch, out (int f1, int f2) value))
        {
            return;
        }

        Player.RunSynchronously(() =>
        {
            (int f1, int f2) = value;

            SineWaveClip.Frequency.Value = f1;
            SineWaveClip2.Frequency.Value = f2;

            SineWaveClip.Amplitude.Value = 0.5f;
            SineWaveClip2.Amplitude.Value = 0.5f;

            Player.RunInUpdates(1, () =>
            {
                Player.Play();
                Player2.Play();

                Player.StartTask(async () =>
                {
                    await Task.Delay(100);

                    if (btn != null)
                    {
                        while (btn.IsPressed)
                        {
                            await default(NextUpdate);
                        }
                    }

                    Player.Stop();
                    Player2.Stop();
                });
            });
        });
    }

    // private static short[] Generate(char digit, int sampleRate = 8000, int durationMs = 100, double amplitude = 0.5)
    // {
    //     if (!Map.TryGetValue(digit, out (int f1, int f2) value))
    //     {
    //         return Array.Empty<short>();
    //     }
    //
    //     (int f1, int f2) = value;
    //
    //     int samples = sampleRate * durationMs / 1000;
    //     short[] buffer = new short[samples];
    //
    //     const double twoPi = 2.0 * Math.PI;
    //
    //     for (int i = 0; i < samples; i++)
    //     {
    //         double t = (double)i / sampleRate;
    //
    //         double sample = Math.Sin(twoPi * f1 * t) + Math.Sin(twoPi * f2 * t);
    //
    //         sample *= amplitude * 0.5;
    //
    //         buffer[i] = (short)(sample * short.MaxValue);
    //     }
    //
    //     return buffer;
    // }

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
            Plugin.Log.LogInfo(message);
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
                    Plugin.Log.LogError(e);
                }
            }

            Plugin.Log.LogInfo("Update loop exited");
        });
    }

    private void UpdateButtonStates()
    {
        if (Phone == null) return;

        CallState state = Phone.CurrentCallState;

        bool canDial = state == CallState.Idle;
        bool canAnswer = state == CallState.Ringing;
        bool canHangup = state == CallState.InCall || state == CallState.LocalHeld || state == CallState.RemoteHeld || state == CallState.Ringing || state == CallState.Dialing;

        if (_dialButton != null && _dialButton.Enabled != canDial)
            _dialButton.RunSynchronously(() => _dialButton.Enabled = canDial);

        if (_answerButton != null && _answerButton.Enabled != canAnswer)
            _answerButton.RunSynchronously(() => _answerButton.Enabled = canAnswer);

        if (_hangupButton != null && _hangupButton.Enabled != canHangup)
            _hangupButton.RunSynchronously(() => _hangupButton.Enabled = canHangup);
    }
    
    public void Dispose()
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
}