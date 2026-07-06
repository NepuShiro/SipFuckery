using FrooxEngine.UIX;

namespace SipFuckery;

public static class Extensions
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