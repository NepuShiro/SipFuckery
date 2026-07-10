using System.Net;
using System.Reflection;
using FrooxEngine;
using SipFuckery.Audio;
using SIPSorcery.Media;
using SIPSorcery.Net.SharpSRTP;
using SIPSorcery.SIP;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;

namespace SipFuckery;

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
            Plugin.Log.LogWarning(e.Message);
            udpChannel = new SIPUDPChannel(new IPEndPoint(IPAddress.Any, 0));
        }

        SIPTCPChannel tcpChannel;
        try
        {
            tcpChannel = new SIPTCPChannel(new IPEndPoint(IPAddress.Any, 5060));
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning(e.Message);
            tcpChannel = new SIPTCPChannel(new IPEndPoint(IPAddress.Any, 0));
        }

        _transport.AddSIPChannel(new List<SIPChannel> { udpChannel, tcpChannel });

        _transport.SIPTransportRequestReceived += SipTransportRequestReceived;

        UserAgent = new SIPUserAgent(_transport, null);
        // UserAgent.OnIncomingCall += OnIncomingCall;

        UserAgent.OnCallHungup += OnCallHungup;
        UserAgent.OnDtmfTone += OnDtmfTone;

        UserAgent.RemotePutOnHold += RemotePutOnHold;
        UserAgent.RemoteTookOffHold += RemoteTookOffHold;

        UserAgent.ServerCallRingTimeout += IncomingTimeout;
        UserAgent.ServerCallCancelled += IncomingCancel;

        wizard.Slot.RunInUpdates(1, TryRegister);

        Plugin.Log.LogInfo("Softphone initialized");
    }

    private Task SipTransportRequestReceived(SIPEndPoint localSIPEndPoint, SIPEndPoint remoteEndPoint, SIPRequest sipRequest)
    {
        if (sipRequest.Method == SIPMethodsEnum.INFO)
        {
            Plugin.Log.LogDebug("SIP " + sipRequest.Method + " request received but no processing has been set up for it, rejecting.");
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
            Plugin.Log.LogDebug("SIP " + sipRequest.Method + " request received but no processing has been set up for it, rejecting.");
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
        Plugin.Log.LogInfo("Registered to PBX: " + uri);
        _wizard.RegisterBtn?.RunSynchronously(() =>
        {
            var orig = _wizard.RegisterBtn.BaseColor.Value;
            _wizard.RegisterBtn.BaseColor.TweenTo(RadiantUI_Constants.Hero.GREEN * 2f, 0.2f);
            _wizard.RegisterBtn.RunInSeconds(0.2f, () => _wizard.RegisterBtn.BaseColor.TweenTo(orig, 0.2f));
        });
    }

    private void RegistrationFailed(SIPURI uri, SIPResponse res, string err)
    {
        Plugin.Log.LogError("Registration failed: " + err);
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
            return;

        CurrentCallState = state;

        bool shouldRing = state == CallState.Ringing;
        bool shouldDial = state == CallState.Dialing;
        _wizard.Slot.RunSynchronously(() =>
        {
            if (shouldRing)
            {
                _wizard.Ring.Play();
            }
            else
            {
                if (_wizard.Ring.IsPlaying) _wizard.Ring.Stop();
            }

            if (shouldDial)
            {
                _wizard.Dial.Play();
            }
            else
            {
                if (_wizard.Dial.IsPlaying) _wizard.Dial.Stop();
            }
        });

        Plugin.Log.LogInfo($"Call state changed -> {state} ({reason})");

        CallStateChanged?.Invoke(this, new CallStateChangedArgs
        {
            State = state,
            Reason = reason
        });
    }

    // private void OnIncomingCall(SIPUserAgent ua, SIPRequest req)
    // {
    //     if (req.URI.Scheme != SIPSchemesEnum.sip) return;
    //
    //     OnIncomingCall(req);
    // }

    private bool OnIncomingCall(SIPRequest request)
    {
        if (CurrentCallState == CallState.InCall) return false;

        Plugin.Log.LogInfo("Incoming call received");

        IsIncomingCall = true;

        _incomingCallAgent = UserAgent.AcceptCall(request);

        SetState(CallState.Ringing, "Incoming call");

        _wizard.Slot.RunSynchronously(() => _wizard.Ring.Play());

        _wizard.Slot.StartTask(async () =>
        {
            DateTime start = DateTime.Now;
            while (IsIncomingCall)
            {
                await Task.Delay(100);

                if ((DateTime.Now - start).TotalSeconds >= 30)
                {
                    Hangup();
                    break;
                }
            }
        });
        return true;
    }

    public void IncomingTimeout(ISIPServerUserAgent uas)
    {
        if (CurrentCallState == CallState.Idle) return;

        Plugin.Log.LogInfo($"Missed Call: {uas.CallRequest.URI}");

        CleanupCall();

        SetState(CallState.Idle, "Incoming Timeout");
    }

    public void IncomingCancel(ISIPServerUserAgent uas, SIPRequest cancelRequest)
    {
        if (CurrentCallState == CallState.Idle) return;

        Plugin.Log.LogInfo($"Missed Call: {uas.CallRequest.URI}");

        CleanupCall();

        SetState(CallState.Idle, "Incoming Canceled");
    }

    private void OnCallHungup(SIPDialogue dialogue)
    {
        Plugin.Log.LogInfo("Call hung up");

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

        _wizard.PlayDtmfLocally(null, dtmf);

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

            Plugin.Log.LogInfo($"Calling {target}");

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
            Plugin.Log.LogError($"StartCall failed: {e}");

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

            Plugin.Log.LogInfo("Answering incoming call");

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
            Plugin.Log.LogError($"AnswerCall failed: {e}");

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
            Plugin.Log.LogError($"Hangup failed: {e}");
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

        _incomingCallAgent = null;

        VoIPMediaSession mediaSession = CurrentMediaSession;
        CurrentMediaSession = null;

        mediaSession?.Dispose();
    }

    public void Kill()
    {
        CleanupCall();

        _registrationUserAgent.Stop();
        _registrationUserAgent = null;

        _transport.SIPTransportRequestReceived -= SipTransportRequestReceived;
        // UserAgent.OnIncomingCall -= OnIncomingCall;
        UserAgent.OnCallHungup -= OnCallHungup;
        UserAgent.OnDtmfTone -= OnDtmfTone;

        UserAgent.Dispose();
        _transport.Dispose();
    }
}