/*
 * DemodEngine.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Тракт приёма: коррекции I/Q, демодуляция, АРУ, громкость.
 */

using System;

namespace SDR_DEV_APP
{
    public enum DemodMode { LSB, USB, CW, FM, AM }

    /// <summary>
    /// Тракт приема: коррекции I/Q → демодуляция → АРУ → громкость.
    /// Логика перенесена из FrmMain (WinForms), состояние сохраняется между блоками.
    /// </summary>
    public sealed class DemodEngine
    {
        // ---- Настройки (меняются из UI) ----
        public DemodMode Mode { get; set; } = DemodMode.USB;
        public float BandwidthHz { get; set; } = 2700f;
        /// <summary>Нижняя граница полосы (НЧ-срез), Гц (для SSB; 0 — без среза).</summary>
        public float PassLowHz { get; set; } = 0f;
        /// <summary>Тон CW (питч), Гц.</summary>
        public float CwPitchHz { get; set; } = 600f;
        public float CenterHz { get; set; } = 0f;
        public bool AgcEnabled { get; set; } = true;
        public float AgcAttackMs { get; set; } = 10f;
        public float AgcDecayMs { get; set; } = 500f;
        public float VolumePercent { get; set; } = 50f;
        public bool Mute { get; set; }

        // Шумоподавитель (squelch) — порог в dBFS, работает до регулятора громкости
        public bool SquelchEnabled { get; set; }
        public float SquelchThresholdDb { get; set; } = -40f;

        public bool SwapIQ { get; set; }
        public bool DcCorrection { get; set; }
        public bool GainBalance { get; set; }
        public float GainRatio { get; set; } = 1f;
        public bool PhaseCorrection { get; set; }
        public float PhaseDeg { get; set; }

        // ---- Свой нотч и NNR в приложении ----
        public bool AppNotchEnabled { get; set; }
        public float AppNotchFreqHz { get; set; } = 1000f;
        public float AppNotchQ { get; set; } = 20f;
        public bool NnrEnabled { get; set; }
        public float NnrStrength { get; set; } = 0.7f;

        // ---- Состояние ----
        private double _sampleRate = 48000;
        private double _demodPhase;

        // FM: перенос в ноль и состояние дискриминатора между блоками
        private double _fmPhase;
        private float _fmPrevI;
        private float _fmPrevQ;
        private bool _fmPrimed;

        private float _agcGain = 1f;
        private float _agcEnv;
        private int _agcHang;

        private float _agcAlphaAttack;
        private float _agcAlphaDecay;
        private float _agcThreshLin;
        private float _agcMaxGainLin;
        private float _agcMinGainLin;
        private int _agcHangSamples;

        // Шумоподавитель
        private float _sqEnv;
        private float _sqGate;
        private float _sqAlphaAttack;
        private float _sqAlphaRelease;
        private float _sqRampStep;
        private bool _sqOpen;

        // Плавное нарастание громкости после старта потока (защита от щелчка)
        private float _fadePos;      // 0..1
        private float _fadeInc;
        private const float FadeInMs = 1000f;

        private readonly AppBiquadNotch _appNotch = new();
        private readonly NnrProcessor _nnr = new();
        private readonly DcBlocker _dcBlocker = new();

        private const float AgcNoiseGate = 0.001f;
        private const float BaseGain = 10.0f;
        private const float AgcTargetDb = -12.0f;

        public DemodEngine()
        {
            RecalcAgc(48000);
        }

        public void SetSampleRate(double fs)
        {
            if (fs <= 0) return;
            _sampleRate = fs;
            _dcBlocker.SetSampleRate(fs);
            RecalcAgc(fs);
            RecalcSquelch(fs);
            RefreshAppNotch();
            _nnr.SetSampleRate(fs);
        }

        /// <summary>Пересчитать коэффициенты АРУ после изменения атаки/спада.</summary>
        public void UpdateAgc() => RecalcAgc(_sampleRate);

        /// <summary>Пересчитать нотч после смены частоты/добротности.</summary>
        public void RefreshAppNotch()
            => _appNotch.Configure((float)_sampleRate, AppNotchFreqHz, AppNotchQ);

        public void ResetNnr() => _nnr.Reset();

        public void Reset()
        {
            _demodPhase = 0;
            _fmPhase = 0;
            _fmPrevI = 0f;
            _fmPrevQ = 0f;
            _fmPrimed = false;
            _agcGain = 1f;
            _agcEnv = 0f;
            _agcHang = 0;
            _fadePos = 0f;
            _fadeInc = 0f;

            DSP.ResetFm();
            DSP.ResetAm();

            _sqEnv = 0f;
            _sqGate = 0f;
            _sqOpen = false;

            _dcBlocker.Reset();
        }

        /// <summary>
        /// Плавно поднимает громкость от 0 до 1 после старта потока.
        /// Кривая — приподнятый косинус: в начале и в конце наклон нулевой,
        /// поэтому стартовые артефакты/щелчки не слышны.
        /// </summary>
        private void ApplyFadeIn(Span<float> audio)
        {
            if (_fadePos >= 1f || audio.Length == 0) return;

            if (_fadeInc <= 0f)
            {
                float fs = MathF.Max(1000f, (float)_sampleRate);
                _fadeInc = 1f / MathF.Max(1f, fs * FadeInMs * 0.001f);
            }

            for (int i = 0; i < audio.Length; i++)
            {
                float gain = 0.5f - 0.5f * MathF.Cos(MathF.PI * _fadePos);
                audio[i] *= gain;

                _fadePos += _fadeInc;
                if (_fadePos >= 1f)
                {
                    _fadePos = 1f;
                    break;
                }
            }
        }

        private void RecalcAgc(double fs)
        {
            float f = (float)fs;
            _agcAlphaAttack = 1.0f - MathF.Exp(-1.0f / (AgcAttackMs * 0.001f * f));
            _agcAlphaDecay = 1.0f - MathF.Exp(-1.0f / (AgcDecayMs * 0.001f * f));
            _agcThreshLin = MathF.Pow(10.0f, AgcTargetDb / 20.0f);
            _agcMaxGainLin = MathF.Pow(10.0f, 40.0f / 20.0f);
            _agcMinGainLin = MathF.Pow(10.0f, -20.0f / 20.0f);
            _agcHangSamples = (int)(0.250f * f);
        }

        /// <summary>Пересчет сглаживания шумоподавителя под частоту дискретизации.</summary>
        private void RecalcSquelch(double fs)
        {
            float f = MathF.Max(1000f, (float)fs);
            _sqAlphaAttack = 1.0f - MathF.Exp(-1.0f / (0.001f * f));   // 1 мс
            _sqAlphaRelease = 1.0f - MathF.Exp(-1.0f / (0.100f * f));  // 100 мс
            _sqRampStep = 1.0f / MathF.Max(1f, 0.010f * f);            // 10 мс
        }

        /// <summary>
        /// Шумоподавитель: если уровень ниже порога — плавно закрываем звук.
        /// Гистерезис ~3 дБ, плавное открытие/закрытие без щелчков.
        /// </summary>
        private float ApplySquelch(float level, float sample)
        {
            float abs = MathF.Abs(level);

            float a = abs > _sqEnv ? _sqAlphaAttack : _sqAlphaRelease;
            _sqEnv += a * (abs - _sqEnv);

            float thr = MathF.Pow(10.0f, SquelchThresholdDb / 20.0f);

            if (_sqOpen)
            {
                if (_sqEnv < thr * 0.7f) _sqOpen = false;
            }
            else
            {
                if (_sqEnv > thr * 1.4f) _sqOpen = true;
            }

            float target = _sqOpen ? 1.0f : 0.0f;
            _sqGate += _sqRampStep * (target - _sqGate);
            _sqGate = Math.Clamp(_sqGate, 0f, 1f);

            return sample * _sqGate;
        }

        /// <summary>
        /// Обработка блока I/Q. audio должен быть длиной не меньше n.
        /// </summary>
        public void Process(Span<float> i, Span<float> q, Span<float> audio)
            => Process(i, q, audio, Span<float>.Empty);

        /// <summary>
        /// Обработка блока I/Q с отдельным сырым аудио-буфером.
        /// rawAudio получает аудио после фиксированного BaseGain и ДО AGC,
        /// notch/NNR/squelch/volume. Длина rawAudio должна быть не меньше n.
        /// </summary>
        public void Process(Span<float> i, Span<float> q, Span<float> audio, Span<float> rawAudio)
        {
            int n = Math.Min(i.Length, Math.Min(q.Length, audio.Length));
            if (n <= 0) return;

            Span<float> iS = i[..n];
            Span<float> qS = q[..n];
            Span<float> aS = audio[..n];

            // ---- Коррекции ----
            if (SwapIQ)
            {
                for (int k = 0; k < n; k++)
                {
                    float t = iS[k];
                    iS[k] = qS[k];
                    qS[k] = t;
                }
            }

            if (DcCorrection) _dcBlocker.Process(iS, qS);
            if (GainBalance) DSP.ApplyGainBalance(qS, GainRatio);
            if (PhaseCorrection) DSP.ApplyPhaseCorrection(iS, qS, PhaseDeg);

            aS.Clear();

            // ---- Демодуляция ----
            float fs = (float)_sampleRate;

            // Для FM уровень для шумоподавителя считаем по I/Q: нормированный
            // выход дискриминатора почти не зависит от уровня сигнала, поэтому
            // по звуку шумодав в FM не работал.
            float iqRms = 0f;
            if (Mode == DemodMode.FM && SquelchEnabled)
            {
                double acc = 0;
                for (int k = 0; k < n; k++)
                    acc += (double)iS[k] * iS[k] + (double)qS[k] * qS[k];
                iqRms = (float)Math.Sqrt(acc / n);
            }

            switch (Mode)
            {
                case DemodMode.LSB:
                {
                    float high = Math.Max(100f, BandwidthHz);
                    float low = Math.Clamp(PassLowHz, 0f, Math.Max(0f, high - 50f));
                    DSP.DemodulateSSB(iS, qS, fs, CenterHz, low, high, DemodulationType.LSB, aS, ref _demodPhase);
                    break;
                }

                case DemodMode.USB:
                {
                    float high = Math.Max(100f, BandwidthHz);
                    float low = Math.Clamp(PassLowHz, 0f, Math.Max(0f, high - 50f));
                    DSP.DemodulateSSB(iS, qS, fs, CenterHz, low, high, DemodulationType.USB, aS, ref _demodPhase);
                    break;
                }

                case DemodMode.CW:
                {
                    // CW: питч сдвигает полосу относительно якорной частоты.
                    // Микшируем на CenterHz (частота звука привязана к якорю),
                    // фильтр пропускает полосу вокруг +pitch: RF-полоса
                    // [CenterHz + pitch - half, CenterHz + pitch + half].
                    float pitch = Math.Clamp(CwPitchHz, 200f, 1200f);
                    float width = Math.Clamp(BandwidthHz, 50f, 1000f);
                    float half = width * 0.5f;
                    float lo = Math.Max(0f, pitch - half);
                    float hi = pitch + half;
                    DSP.DemodulateSSB(iS, qS, fs, CenterHz, lo, hi,
                        DemodulationType.USB, aS, ref _demodPhase, DSP.CwFirOrder);
                    break;
                }

                case DemodMode.AM:
                    DSP.DemodulateAM(iS, qS, fs, CenterHz, BandwidthHz, aS, ref _demodPhase);
                    break;

                case DemodMode.FM:
                    DSP.DemodulateFM(iS, qS, fs, CenterHz, aS, BandwidthHz,
                                     ref _fmPhase, ref _fmPrevI, ref _fmPrevQ, ref _fmPrimed);
                    break;
            }

            // ---- Сырой аудиобуфер для анализа: после BaseGain, до AGC ----
            bool haveRaw = rawAudio.Length >= n;
            if (haveRaw)
            {
                for (int k = 0; k < n; k++)
                    rawAudio[k] = aS[k] * BaseGain;
            }

            if (Mute)
            {
                aS.Clear();
                return;
            }

            // ---- АРУ + громкость ----
            float volumeGain = VolumePercent / 100.0f;

            float gain = _agcGain;
            float envAvg = _agcEnv;
            int hang = _agcHang;

            for (int k = 0; k < n; k++)
            {
                float sample = haveRaw ? rawAudio[k] : aS[k] * BaseGain;
                float sqLevel;

                if (AgcEnabled)
                {
                    float env = MathF.Abs(sample);

                    if (env > envAvg) envAvg += _agcAlphaAttack * (env - envAvg);
                    else envAvg += _agcAlphaDecay * (env - envAvg);

                    // Уровень для шумоподавителя берём ДО шумового порога АРУ:
                    // иначе пол AgcNoiseGate не даёт гейту закрыться на малых
                    // порогах, и часть шкалы «не работает».
                    sqLevel = envAvg;

                    if (envAvg < AgcNoiseGate) envAvg = AgcNoiseGate;

                    float requiredGain = _agcThreshLin / (envAvg + 1e-9f);
                    if (requiredGain > _agcMaxGainLin) requiredGain = _agcMaxGainLin;
                    if (requiredGain < _agcMinGainLin) requiredGain = _agcMinGainLin;

                    if (envAvg > _agcThreshLin * 1.5f)
                    {
                        hang = _agcHangSamples;
                    }
                    else if (hang > 0)
                    {
                        hang--;
                        if (requiredGain > gain) requiredGain = gain;
                    }

                    if (requiredGain < gain) gain += _agcAlphaAttack * (requiredGain - gain);
                    else gain += _agcAlphaDecay * (requiredGain - gain);

                    sample *= gain;

                    if (sample > 1.0f) sample = 1.0f;
                    else if (sample < -1.0f) sample = -1.0f;
                }
                else
                {
                    gain = 1.0f;
                    envAvg = 0.0f;
                    hang = 0;
                    sqLevel = sample;
                }

                if (SquelchEnabled)
                {
                    // В FM — уровень I/Q (уже нормирован), в остальных модах —
                    // огибающая звука в dBFS. rawAudio умножен на BaseGain,
                    // поэтому делим обратно: порог слайдера = реальные dBFS.
                    float level = Mode == DemodMode.FM ? iqRms : sqLevel / BaseGain;
                    sample = ApplySquelch(level, sample);
                }

                sample *= volumeGain;
                aS[k] = Math.Clamp(sample, -1.0f, 1.0f);
            }

            _agcGain = gain;
            _agcEnv = envAvg;
            _agcHang = hang;

            ApplyAppEffects(aS);
            ApplyFadeIn(aS);
        }

        /// <summary>
        /// Внешний (уже демодулированный устройством) звук:
        /// приложение применяет свой нотч, NNR и громкость.
        /// </summary>
        public void ProcessExternalAudio(Span<float> audio)
            => ProcessExternalAudio(audio, Span<float>.Empty);

        /// <summary>
        /// Внешний звук с отдельным сырым буфером: копия входа до mute,
        /// notch/NNR, squelch и громкости.
        /// </summary>
        public void ProcessExternalAudio(Span<float> audio, Span<float> rawAudio)
        {
            if (rawAudio.Length >= audio.Length)
                audio.CopyTo(rawAudio);

            if (Mute)
            {
                audio.Clear();
                return;
            }

            ApplyAppEffects(audio);

            if (SquelchEnabled)
            {
                // Уровень — по входу до нотча/NNR, чтобы обработка не
                // сдвигала порог шумодава.
                bool haveRawSq = rawAudio.Length >= audio.Length;
                for (int k = 0; k < audio.Length; k++)
                {
                    float level = haveRawSq ? rawAudio[k] : audio[k];
                    audio[k] = ApplySquelch(level, audio[k]);
                }
            }

            float vol = VolumePercent / 100.0f;
            for (int k = 0; k < audio.Length; k++)
                audio[k] = Math.Clamp(audio[k] * vol, -1.0f, 1.0f);

            ApplyFadeIn(audio);
        }

        private void ApplyAppEffects(Span<float> audio)
        {
            if (AppNotchEnabled) _appNotch.Process(audio);
            if (NnrEnabled) _nnr.Process(audio, NnrStrength);
        }

        // =====================================================================
        // Режекторный фильтр приложения (RBJ biquad notch)
        // =====================================================================
        private sealed class AppBiquadNotch
        {
            private float _b0 = 1f, _b1, _b2, _a1, _a2;
            private float _x1, _x2, _y1, _y2;
            private float _fs = 48000f, _f0 = -1f, _q = -1f;

            public void Configure(float fs, float f0, float q)
            {
                if (fs <= 0) return;

                f0 = Math.Clamp(f0, 20f, fs * 0.45f);
                q = Math.Clamp(q, 1f, 100f);

                if (Math.Abs(fs - _fs) < 0.01f && Math.Abs(f0 - _f0) < 0.01f && Math.Abs(q - _q) < 0.001f)
                    return;

                _fs = fs;
                _f0 = f0;
                _q = q;

                double w0 = 2.0 * Math.PI * f0 / fs;
                double cosw = Math.Cos(w0);
                double alpha = Math.Sin(w0) / (2.0 * q);
                double a0 = 1.0 + alpha;

                _b0 = (float)(1.0 / a0);
                _b1 = (float)(-2.0 * cosw / a0);
                _b2 = _b0;
                _a1 = (float)(-2.0 * cosw / a0);
                _a2 = (float)((1.0 - alpha) / a0);
            }

            public void Process(Span<float> s)
            {
                for (int i = 0; i < s.Length; i++)
                {
                    float x = s[i];
                    float y = _b0 * x + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;

                    _x2 = _x1;
                    _x1 = x;
                    _y2 = _y1;
                    _y1 = y;

                    s[i] = y;
                }
            }
        }
    }
}
