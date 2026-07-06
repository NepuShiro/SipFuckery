using System.Diagnostics;
using System.Net;
using Elements.Assets;
using FrooxEngine;
using SIPSorcery.Media;
using SIPSorceryMedia.Abstractions;

namespace SipFuckery.Audio;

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