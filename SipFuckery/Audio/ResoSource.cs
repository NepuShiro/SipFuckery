using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace SipFuckery.Audio;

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
            Plugin.Log.LogError($"Audio loop error: {e}");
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