import { afterEach, describe, expect, it, vi } from 'vitest';
import { AudioManager, BACKGROUND_MUSIC_URL, SFX_SAMPLE_URLS } from './audio';

class FakeAudioParam {
  value = 0;

  setTargetAtTime(value: number): void { this.value = value; }
  setValueAtTime(value: number): void { this.value = value; }
  exponentialRampToValueAtTime(value: number): void { this.value = value; }
}

class FakeAudioNode {
  connect(): void {}
  disconnect(): void {}
}

class FakeGain extends FakeAudioNode {
  readonly gain = new FakeAudioParam();
}

class FakeBufferSource extends FakeAudioNode {
  buffer: unknown = null;
  loop = false;
  readonly playbackRate = new FakeAudioParam();
  start(): void {}
  stop(): void {}
}

class FakeAudioContext {
  readonly currentTime = 1;
  readonly sampleRate = 8;
  readonly state = 'running';
  readonly destination = {};
  readonly sources: FakeBufferSource[] = [];
  readonly decodedBuffer = { decoded: true };
  readonly decodeAudioData = vi.fn(async () => this.decodedBuffer);

  createGain(): FakeGain { return new FakeGain(); }

  createBufferSource(): FakeBufferSource {
    const source = new FakeBufferSource();
    this.sources.push(source);
    return source;
  }

  createBiquadFilter(): FakeAudioNode & { frequency: FakeAudioParam; Q: FakeAudioParam } {
    return Object.assign(new FakeAudioNode(), {
      frequency: new FakeAudioParam(),
      Q: new FakeAudioParam(),
    });
  }

  createOscillator(): FakeAudioNode & { frequency: FakeAudioParam } {
    return Object.assign(new FakeAudioNode(), {
      frequency: new FakeAudioParam(),
      start: () => undefined,
      stop: () => undefined,
    });
  }

  createBuffer(_channels: number, length: number, _sampleRate: number): { getChannelData: () => Float32Array } {
    const data = new Float32Array(length);
    return { getChannelData: () => data };
  }

  async close(): Promise<void> {}
}

class FakeAudioElement {
  src = '';
  loop = false;
  preload = '';
  volume = 1;
  paused = true;
  readonly play = vi.fn(async () => { this.paused = false; });
  readonly pause = vi.fn(() => { this.paused = true; });
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('sampled sound effects', () => {
  it('maps every issue sound to a local asset', () => {
    expect(SFX_SAMPLE_URLS).toEqual({
      click: '/sounds/button-click.ogg',
      spell: '/sounds/spell-cast.ogg',
      'step-floor': '/sounds/footsteps.ogg',
      'step-stone': '/sounds/footsteps.ogg',
      'step-snow': '/sounds/footstep-snow.ogg',
      gobstone: '/sounds/gobstone-hit.ogg',
      flip: '/sounds/card-flip.ogg',
      door: '/sounds/door-open.ogg',
    });
  });

  it('loads each asset once, plays decoded samples and respects mute', async () => {
    const context = new FakeAudioContext();
    vi.stubGlobal('window', { AudioContext: function AudioContext() { return context; } });
    vi.stubGlobal('Audio', function Audio() { return new FakeAudioElement(); });
    const fetchMock = vi.fn(async (_url: string) => ({
      ok: true,
      arrayBuffer: async () => new ArrayBuffer(8),
    }));
    vi.stubGlobal('fetch', fetchMock);
    const audio = new AudioManager({ quality: 'high', reducedMotion: false, muted: false, volume: 0.7 });

    try {
      audio.unlock();
      await vi.waitFor(() => expect(context.decodeAudioData).toHaveBeenCalledTimes(7));
      await new Promise<void>((resolve) => setTimeout(resolve, 0));

      expect(fetchMock).toHaveBeenCalledTimes(7);
      expect(fetchMock.mock.calls.map(([url]) => url)).toEqual(expect.arrayContaining([
        '/sounds/button-click.ogg',
        '/sounds/spell-cast.ogg',
        '/sounds/footsteps.ogg',
        '/sounds/footstep-snow.ogg',
        '/sounds/gobstone-hit.ogg',
        '/sounds/card-flip.ogg',
        '/sounds/door-open.ogg',
      ]));

      const sourceCount = context.sources.length;
      audio.play('spell');
      expect(context.sources.length).toBe(sourceCount + 1);
      expect(context.sources.at(-1)?.buffer).toBe(context.decodedBuffer);

      audio.play('step-floor');
      audio.play('step-stone');
      audio.play('click');
      expect(context.sources.length).toBe(sourceCount + 4);
      expect(context.sources.at(-1)?.buffer).toBe(context.decodedBuffer);

      audio.setMuted(true);
      audio.play('door');
      expect(context.sources.length).toBe(sourceCount + 4);
    } finally {
      audio.dispose();
    }
  });
});


describe('background music', () => {
  it('loops one stream across unlocks and follows volume and mute', () => {
    const context = new FakeAudioContext();
    const music = new FakeAudioElement();
    let musicInstances = 0;
    vi.stubGlobal('window', { AudioContext: function AudioContext() { return context; } });
    vi.stubGlobal('Audio', function Audio(url: string) {
      musicInstances += 1;
      music.src = url;
      return music;
    });
    vi.stubGlobal('fetch', vi.fn(async () => ({ ok: false })));
    const audio = new AudioManager({ quality: 'high', reducedMotion: false, muted: false, volume: 0.7 });

    audio.unlock();
    expect(musicInstances).toBe(1);
    expect(music.src).toBe(BACKGROUND_MUSIC_URL);
    expect(music.loop).toBe(true);
    expect(music.preload).toBe('none');
    expect(music.volume).toBeCloseTo(0.7 * 0.22);
    expect(music.play).toHaveBeenCalledTimes(1);

    audio.unlock();
    expect(musicInstances).toBe(1);
    expect(music.play).toHaveBeenCalledTimes(1);

    audio.setMuted(true);
    expect(music.volume).toBe(0);
    audio.setVolume(0.5);
    expect(music.volume).toBe(0);
    audio.setMuted(false);
    expect(music.volume).toBeCloseTo(0.5 * 0.22);

    audio.dispose();
    expect(music.pause).toHaveBeenCalledTimes(1);
  });
});
