import { ClientSettings } from '../settings';

export type SfxName =
  | 'ui'
  | 'click'
  | 'throw'
  | 'impact'
  | 'hit'
  | 'purchase'
  | 'error'
  | 'consume'
  | 'door'
  | 'flip'
  | 'explode'
  | 'chess'
  | 'win'
  | 'lose'
  | 'clear'
  | 'spell'
  | 'step-floor'
  | 'step-stone'
  | 'step-snow'
  | 'gobstone';

export const SFX_SAMPLE_URLS = {
  click: '/sounds/button-click.ogg',
  spell: '/sounds/spell-cast.ogg',
  'step-floor': '/sounds/footsteps.ogg',
  'step-stone': '/sounds/footsteps.ogg',
  'step-snow': '/sounds/footstep-snow.ogg',
  gobstone: '/sounds/gobstone-hit.ogg',
  flip: '/sounds/card-flip.ogg',
  door: '/sounds/door-open.ogg',
} as const satisfies Partial<Record<SfxName, string>>;

type SampledSfxName = keyof typeof SFX_SAMPLE_URLS;

const SAMPLE_VOLUMES: Record<SampledSfxName, number> = {
  click: 0.6,
  spell: 0.75,
  'step-floor': 0.5,
  'step-stone': 0.45,
  'step-snow': 0.55,
  gobstone: 0.8,
  flip: 0.7,
  door: 0.8,
};

export const BACKGROUND_MUSIC_URL = '/sounds/background-music.mp3';
const BACKGROUND_MUSIC_VOLUME = 0.22;

export class AudioManager {
  private context: AudioContext | null = null;
  private master: GainNode | null = null;
  private ambientGain: GainNode | null = null;
  private ambientNodes: AudioNode[] = [];
  private chimeTimer: ReturnType<typeof setTimeout> | null = null;
  private noiseBuffer: AudioBuffer | null = null;
  private readonly sampleBuffers = new Map<string, AudioBuffer>();
  private readonly sampleLoads = new Map<string, Promise<void>>();
  private music: HTMLAudioElement | null = null;
  private muted: boolean;
  private volume: number;
  private unlocked = false;

  constructor(settings: ClientSettings) {
    this.muted = settings.muted;
    this.volume = settings.volume;
  }

  get isMuted(): boolean {
    return this.muted;
  }

  unlock(): void {
    if (this.unlocked && this.context) {
      if (this.context.state === 'suspended') void this.context.resume();
      this.startMusic();
      return;
    }
    this.startMusic();
    const Ctor = window.AudioContext ?? (window as Window & { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
    if (!Ctor) return;
    try {
      this.context = new Ctor();
      this.master = this.context.createGain();
      this.master.gain.value = this.muted ? 0 : this.volume;
      this.master.connect(this.context.destination);
      this.noiseBuffer = this.createNoiseBuffer(this.context, 2.5);
      this.unlocked = true;
      this.loadSamples();
      this.startAmbient();
    } catch {
      this.context = null;
    }
  }

  setMuted(muted: boolean): void {
    this.muted = muted;
    this.syncMusicVolume();
    if (this.master && this.context) {
      this.master.gain.setTargetAtTime(muted ? 0 : this.volume, this.context.currentTime, 0.05);
    }
  }

  setVolume(volume: number): void {
    this.volume = Math.min(1, Math.max(0, volume));
    this.syncMusicVolume();
    if (this.master && this.context && !this.muted) {
      this.master.gain.setTargetAtTime(this.volume, this.context.currentTime, 0.05);
    }
  }

  play(name: SfxName, intensity = 1): void {
    if (!this.context || !this.master || this.muted) return;
    if (this.context.state === 'suspended') void this.context.resume();
    const t = this.context.currentTime;
    const level = Math.min(1.5, Math.max(0.1, intensity));

    if (name in SFX_SAMPLE_URLS && this.playSample(name as SampledSfxName, level)) return;

    switch (name) {
      case 'click':
        this.tone(760, 0.035, 'sine', 0.07 * level, t, 1040);
        break;
      case 'ui':
        this.tone(620, 0.04, 'sine', 0.08 * level, t, 880);
        break;
      case 'throw':
        this.noise(0.18, 900, 2400, 0.16 * level, t);
        this.tone(320, 0.14, 'sine', 0.06 * level, t, 140);
        break;
      case 'impact':
        this.noise(0.14, 300, 1100, 0.2 * level, t);
        this.tone(110, 0.12, 'sine', 0.14 * level, t, 55);
        break;
      case 'hit':
        this.tone(880, 0.08, 'triangle', 0.12 * level, t, 1320);
        this.tone(1320, 0.14, 'sine', 0.08 * level, t + 0.05, 1760);
        break;
      case 'purchase':
        this.tone(1560, 0.06, 'triangle', 0.12 * level, t, 2100);
        this.tone(2100, 0.18, 'sine', 0.09 * level, t + 0.05, 2600);
        break;
      case 'error':
        this.tone(180, 0.16, 'sawtooth', 0.06 * level, t, 130);
        break;
      case 'consume':
        this.noise(0.3, 1800, 4200, 0.06 * level, t);
        this.tone(523, 0.12, 'sine', 0.07 * level, t, 659);
        this.tone(784, 0.22, 'sine', 0.06 * level, t + 0.08, 1046);
        break;
      case 'door':
        this.tone(140, 0.18, 'triangle', 0.12 * level, t, 90);
        this.tone(660, 0.12, 'sine', 0.05 * level, t + 0.08, 880);
        break;
      case 'flip':
        this.noise(0.09, 1200, 3200, 0.1 * level, t);
        break;
      case 'explode':
        this.noise(0.4, 80, 500, 0.28 * level, t);
        this.tone(90, 0.32, 'sawtooth', 0.1 * level, t, 40);
        break;
      case 'chess':
        this.tone(420, 0.05, 'square', 0.06 * level, t, 260);
        this.noise(0.05, 500, 1500, 0.08 * level, t);
        break;
      case 'clear':
        this.noise(0.22, 400, 1600, 0.09 * level, t);
        break;
      case 'spell':
        this.noise(0.24, 1400, 5200, 0.08 * level, t);
        this.tone(440, 0.3, 'sine', 0.09 * level, t, 1320);
        this.tone(880, 0.24, 'triangle', 0.06 * level, t + 0.08, 1760);
        break;
      case 'step-floor':
        this.noise(0.08, 180, 700, 0.07 * level, t);
        this.tone(120, 0.07, 'sine', 0.04 * level, t, 80);
        break;
      case 'step-stone':
        this.noise(0.07, 700, 2200, 0.08 * level, t);
        this.tone(240, 0.05, 'triangle', 0.035 * level, t, 150);
        break;
      case 'step-snow':
        this.noise(0.13, 350, 1600, 0.08 * level, t);
        break;
      case 'gobstone':
        this.noise(0.09, 800, 2600, 0.14 * level, t);
        this.tone(520, 0.1, 'triangle', 0.1 * level, t, 240);
        break;
      case 'win':
        [523, 659, 784, 1046].forEach((freq, i) => this.tone(freq, 0.22, 'triangle', 0.1 * level, t + i * 0.11));
        break;
      case 'lose':
        [392, 330, 262].forEach((freq, i) => this.tone(freq, 0.28, 'sine', 0.09 * level, t + i * 0.14));
        break;
    }
  }

  private startMusic(): void {
    if (this.music) {
      if (this.music.paused) void this.music.play().catch(() => undefined);
      return;
    }
    try {
      this.music = new Audio(BACKGROUND_MUSIC_URL);
      this.music.loop = true;
      this.music.preload = 'auto';
      this.syncMusicVolume();
      void this.music.play().catch(() => undefined);
    } catch {
      this.music = null;
    }
  }

  private syncMusicVolume(): void {
    if (this.music) this.music.volume = this.muted ? 0 : this.volume * BACKGROUND_MUSIC_VOLUME;
  }

  private loadSamples(): void {
    const ctx = this.context;
    if (!ctx) return;
    const urls = new Set<string>(Object.values(SFX_SAMPLE_URLS));
    for (const url of urls) {
      if (this.sampleBuffers.has(url) || this.sampleLoads.has(url)) continue;
      const load = fetch(url)
        .then((response) => {
          if (!response.ok) throw new Error(`Audio sample request failed: ${response.status}`);
          return response.arrayBuffer();
        })
        .then((data) => ctx.decodeAudioData(data))
        .then((buffer) => {
          this.sampleBuffers.set(url, buffer);
        })
        .catch(() => undefined)
        .finally(() => {
          if (!this.sampleBuffers.has(url)) this.sampleLoads.delete(url);
        });
      this.sampleLoads.set(url, load);
    }
  }

  private playSample(name: SampledSfxName, level: number): boolean {
    if (!this.context || !this.master) return false;
    const buffer = this.sampleBuffers.get(SFX_SAMPLE_URLS[name]);
    if (!buffer) return false;
    const source = this.context.createBufferSource();
    const gain = this.context.createGain();
    source.buffer = buffer;
    if (name.startsWith('step-')) {
      source.playbackRate.value = 0.96 + Math.random() * 0.08;
    }
    gain.gain.value = SAMPLE_VOLUMES[name] * level;
    source.connect(gain);
    gain.connect(this.master);
    source.start(this.context.currentTime);
    return true;
  }

  private startAmbient(): void {
    if (!this.context || !this.master || !this.noiseBuffer) return;
    const ctx = this.context;
    this.ambientGain = ctx.createGain();
    this.ambientGain.gain.value = 0.18;
    this.ambientGain.connect(this.master);

    const wind = ctx.createBufferSource();
    wind.buffer = this.noiseBuffer;
    wind.loop = true;
    const filter = ctx.createBiquadFilter();
    filter.type = 'lowpass';
    filter.frequency.value = 420;
    filter.Q.value = 0.6;
    const lfo = ctx.createOscillator();
    lfo.frequency.value = 0.08;
    const lfoGain = ctx.createGain();
    lfoGain.gain.value = 180;
    lfo.connect(lfoGain);
    lfoGain.connect(filter.frequency);
    wind.connect(filter);
    filter.connect(this.ambientGain);
    wind.start();
    lfo.start();
    this.ambientNodes.push(wind, filter, lfo, lfoGain);
    this.scheduleChime();
  }

  private scheduleChime(): void {
    if (!this.context || !this.ambientGain) return;
    const scale = [523.25, 587.33, 659.25, 783.99, 880.0, 1046.5];
    const playChime = () => {
      if (!this.context || !this.ambientGain) return;
      const t = this.context.currentTime;
      const root = scale[Math.floor(Math.random() * scale.length)];
      this.ambientBell(root, t, 0.05);
      if (Math.random() > 0.4) this.ambientBell(root * 1.5, t + 0.6, 0.03);
      this.chimeTimer = setTimeout(playChime, 7000 + Math.random() * 8000);
    };
    this.chimeTimer = setTimeout(playChime, 2500);
  }

  private ambientBell(freq: number, start: number, gainValue: number): void {
    if (!this.context || !this.ambientGain) return;
    const osc = this.context.createOscillator();
    const gain = this.context.createGain();
    osc.type = 'sine';
    osc.frequency.value = freq;
    gain.gain.setValueAtTime(0.0001, start);
    gain.gain.exponentialRampToValueAtTime(gainValue, start + 0.04);
    gain.gain.exponentialRampToValueAtTime(0.0001, start + 2.4);
    osc.connect(gain);
    gain.connect(this.ambientGain);
    osc.start(start);
    osc.stop(start + 2.5);
  }

  private tone(freq: number, duration: number, type: OscillatorType, volume: number, start: number, endFreq?: number): void {
    if (!this.context || !this.master) return;
    const osc = this.context.createOscillator();
    const gain = this.context.createGain();
    osc.type = type;
    osc.frequency.setValueAtTime(freq, start);
    if (endFreq !== undefined) {
      osc.frequency.exponentialRampToValueAtTime(Math.max(20, endFreq), start + duration);
    }
    gain.gain.setValueAtTime(0.0001, start);
    gain.gain.exponentialRampToValueAtTime(volume, start + 0.008);
    gain.gain.exponentialRampToValueAtTime(0.0001, start + duration);
    osc.connect(gain);
    gain.connect(this.master);
    osc.start(start);
    osc.stop(start + duration + 0.02);
  }

  private noise(duration: number, lowFreq: number, highFreq: number, volume: number, start: number): void {
    if (!this.context || !this.master || !this.noiseBuffer) return;
    const source = this.context.createBufferSource();
    source.buffer = this.noiseBuffer;
    const filter = this.context.createBiquadFilter();
    filter.type = 'bandpass';
    filter.frequency.setValueAtTime(highFreq, start);
    filter.frequency.exponentialRampToValueAtTime(Math.max(40, lowFreq), start + duration);
    filter.Q.value = 0.8;
    const gain = this.context.createGain();
    gain.gain.setValueAtTime(volume, start);
    gain.gain.exponentialRampToValueAtTime(0.0001, start + duration);
    source.connect(filter);
    filter.connect(gain);
    gain.connect(this.master);
    source.start(start, Math.random());
    source.stop(start + duration + 0.02);
  }

  private createNoiseBuffer(ctx: AudioContext, seconds: number): AudioBuffer {
    const length = Math.floor(ctx.sampleRate * seconds);
    const buffer = ctx.createBuffer(1, length, ctx.sampleRate);
    const channel = buffer.getChannelData(0);
    let last = 0;
    for (let i = 0; i < length; i += 1) {
      const white = Math.random() * 2 - 1;
      last = (last + 0.02 * white) / 1.02;
      channel[i] = last * 3.2;
    }
    return buffer;
  }

  dispose(): void {
    this.music?.pause();
    this.music = null;
    if (this.chimeTimer !== null) clearTimeout(this.chimeTimer);
    for (const node of this.ambientNodes) {
      if ('stop' in node && typeof (node as AudioBufferSourceNode).stop === 'function') {
        try { (node as AudioBufferSourceNode).stop(); } catch { /* ignore */ }
      }
      node.disconnect();
    }
    this.ambientNodes = [];
    if (this.context) void this.context.close();
    this.context = null;
    this.unlocked = false;
  }
}
