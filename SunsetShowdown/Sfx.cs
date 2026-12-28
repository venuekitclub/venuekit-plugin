using Dalamud.Game.Config;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SunsetShowdown;

// 🔊 Sound effects of the world view (Settings → "Sound effects", on, quiet by default).
//  • the sounds are our own (made by synthesis, in sounds/*.wav, inside the plugin – no licences)
//  • they follow the game's volume: master × sound effects, and are silent when one of them is muted
//  • played through Windows (NAudio): one mixer, so many sounds can overlap
// Anything that goes wrong here only switches the sounds off – the game and the plugin keep running.
public sealed partial class Plugin
{
	private WaveOutEvent? _sfxOut;
	private MixingSampleProvider? _sfxMix;
	private readonly Dictionary<string, float[]> _sfx = new();
	private readonly List<(double At, string Name, float Vol)> _sfxQ = new();
	private bool _sfxFailed;
	private static readonly WaveFormat SfxFormat = WaveFormat.CreateIeeeFloatWaveFormat(22050, 1);

	private void SfxInit()
	{
		if (_sfxMix != null || _sfxFailed) return;
		try
		{
			var asm = typeof(Plugin).Assembly;
			foreach (var res in asm.GetManifestResourceNames().Where(n => n.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)))
			{
				using var st = asm.GetManifestResourceStream(res);
				if (st == null) continue;
				using var rd = new WaveFileReader(st);
				var sp = rd.ToSampleProvider();
				var buf = new List<float>(); var tmp = new float[4096]; int n;
				while ((n = sp.Read(tmp, 0, tmp.Length)) > 0) for (int i = 0; i < n; i++) buf.Add(tmp[i]);
				string name = Path.GetFileNameWithoutExtension(res); int dot = name.LastIndexOf('.'); if (dot >= 0) name = name[(dot + 1)..];
				_sfx[name] = buf.ToArray();
			}
			_sfxMix = new MixingSampleProvider(SfxFormat) { ReadFully = true };
			_sfxOut = new WaveOutEvent { DesiredLatency = 120 };
			_sfxOut.Init(_sfxMix);
			_sfxOut.Play();
		}
		catch (Exception e) { _sfxFailed = true; Services.Log.Warning("sound effects off: " + e.Message); SfxDispose(); }
	}

	// the game's volume for sound effects (0..1): master × sound effects, 0 when muted
	private static float GameSeVolume()
	{
		try
		{
			uint m = 100, se = 100, mm = 0, sm = 0;
			Services.GameConfig.System.TryGet(SystemConfigOption.SoundMaster, out m);
			Services.GameConfig.System.TryGet(SystemConfigOption.SoundSe, out se);
			Services.GameConfig.System.TryGet(SystemConfigOption.IsSndMaster, out mm);
			Services.GameConfig.System.TryGet(SystemConfigOption.IsSndSe, out sm);
			if (mm != 0 || sm != 0) return 0;
			return Math.Clamp(m / 100f, 0, 1) * Math.Clamp(se / 100f, 0, 1);
		}
		catch { return 1; }
	}

	// play a sound now (or after a delay in seconds)
	private void Sfx(string name, double delay = 0, float vol = 1)
	{
		if (!_cfg.Sfx || _sfxFailed) return;
		_sfxQ.Add((Time + delay, name, vol));
	}

	// every frame: start the sounds that are due
	private void SfxTick()
	{
		if (_sfxQ.Count == 0) return;
		if (!_cfg.Sfx || _sfxFailed) { _sfxQ.Clear(); return; }
		SfxInit();
		if (_sfxMix == null) { _sfxQ.Clear(); return; }
		double now = Time;
		for (int i = _sfxQ.Count - 1; i >= 0; i--)
		{
			var (at, name, v) = _sfxQ[i];
			if (at > now) continue;
			_sfxQ.RemoveAt(i);
			if (now - at > 1.5 || !_sfx.TryGetValue(name, out var data)) continue;   // too late (window hidden …) or unknown
			float vol = Math.Clamp(_cfg.SfxVolume, 0, 1) * v * GameSeVolume();
			if (vol <= 0.001f) continue;
			try
			{
				if (_sfxMix.MixerInputs.Count() > 12) continue;   // not too many at once
				_sfxMix.AddMixerInput(new VolumeSampleProvider(new SfxSound(data)) { Volume = vol });
			}
			catch (Exception e) { Services.Log.Info("sound: " + e.Message); }
		}
	}

	private void SfxDispose()
	{
		try { _sfxOut?.Stop(); } catch { }
		try { _sfxOut?.Dispose(); } catch { }
		_sfxOut = null; _sfxMix = null;
	}

	// one sound from memory
	private sealed class SfxSound : ISampleProvider
	{
		private readonly float[] _d; private int _p;
		public SfxSound(float[] d) { _d = d; }
		public WaveFormat WaveFormat => SfxFormat;
		public int Read(float[] buffer, int offset, int count)
		{
			int n = Math.Min(count, _d.Length - _p);
			if (n <= 0) return 0;
			Array.Copy(_d, _p, buffer, offset, n); _p += n;
			return n;
		}
	}
}
