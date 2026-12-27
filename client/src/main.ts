import Phaser from 'phaser';
import './ui/styles.css';
import { AudioManager } from './audio/audio';
import { worldStore } from './game/worldStore';
import { getDiagnostics, registerSceneDiagnosticsProvider } from './game/diagnostics';
import { realtimeClient } from './net/connection';
import { api } from './net/http';
import type { AuthConfigDto, PlayerProfileDto, SessionInfo } from './net/http';
import { SettingsSync } from './net/settingsSync';
import { hasVkLaunchParams, initVkMiniApp } from './net/vkMiniApp';
import { BootScene } from './scenes/BootScene';
import { createPhaserGameConfig, WorldScene } from './scenes/WorldScene';
import { loadSettings, saveSettings } from './settings';
import { AuthResult, AuthScreen } from './ui/authScreen';
import { DevMockModal } from './ui/devMockModal';
import { VkVotesModal } from './ui/vkVotesModal';
import { YooKassaModal } from './ui/yooKassaModal';
import { clear, isButtonClickTarget } from './ui/dom';
import { installAutoFullscreenOnFirstGesture, registerServiceWorker, setLandscapeRequired } from './ui/fullscreen';
import { installScreenWakeLock } from './ui/wakeLock';
import { Hud } from './ui/hud';
import { MenuModal } from './ui/menuModal';
import { MapModal } from './ui/mapModal';
import { MinigamesHub } from './ui/minigames/minigamesHub';
import { EconomyModal } from './ui/shopModal';
import { WardrobeModal } from './ui/wardrobeModal';
import { detectTouchDevice, TouchControls } from './ui/touchControls';
import { WinterAtlas } from './art/atlas';
import { NpcDialogue } from './ui/dialogue';
import { MagicModal } from './ui/magicModal';
import { DuelPanel } from './ui/duelPanel';
import { ProgressionModal } from './ui/progressionModal';
import { ProfileSetupScreen } from './ui/profileSetupScreen';
import { OnboardingHints, type OnboardingHintTarget } from './ui/onboardingHints';
import { areHintsSeen, GUIDE_NPC, isTutorialDone, markHintsSeen, markTutorialDone } from './game/tutorial';

class HogsmeadeApp {
  private readonly gameContainer: HTMLElement;
  private readonly uiRoot: HTMLElement;
  private readonly splash: HTMLElement;
  private readonly settings = loadSettings();
  private readonly audio = new AudioManager(this.settings);
  private readonly settingsSync = new SettingsSync((next) => {
    Object.assign(this.settings, next);
    saveSettings(next);
    this.audio.setMuted(next.muted);
    this.audio.setVolume(next.volume);
    this.worldScene?.applySettings(next);
  });

  private phaserGame: Phaser.Game | null = null;
  private worldScene: WorldScene | null = null;
  private hud: Hud | null = null;
  private touchControls: TouchControls | null = null;
  private economyModal: EconomyModal | null = null;
  private magicModal: MagicModal | null = null;
  private wardrobeModal: WardrobeModal | null = null;
  private devMockModal: DevMockModal | null = null;
  private vkVotesModal: VkVotesModal | null = null;
  private yooKassaModal: YooKassaModal | null = null;
  private authConfig: AuthConfigDto | null = null;
  private activeSession: SessionInfo | null = null;
  private menuModal: MenuModal | null = null;
  private duelPanel: DuelPanel | null = null;
  private progressionModal: ProgressionModal | null = null;
  private dialogue: NpcDialogue | null = null;
  private minigames: MinigamesHub | null = null;
  private mapModal: MapModal | null = null;
  private authScreen: AuthScreen | null = null;
  private gameGeneration = 0;
  private accountStateReady: Promise<void> = Promise.resolve();
  private hudTimer = 0;
  private splashHideTimer = 0;
  private unsubscribeFirstChunk: (() => void) | null = null;
  private onboardingHints: OnboardingHints | null = null;
  private onboardingTimer = 0;
  private tutorialDialogueTimer = 0;
  private onboardingStarted = false;
  private touchRoot: HTMLElement | null = null;
  private readonly isTouch = detectTouchDevice();

  constructor() {
    if (this.isTouch) {
      document.documentElement.classList.add('touch-device');
      installAutoFullscreenOnFirstGesture();
      installScreenWakeLock();
    }

    const gameContainer = document.getElementById('game');
    const uiRoot = document.getElementById('ui');
    const splash = document.getElementById('boot-splash');
    if (!gameContainer || !uiRoot || !splash) {
      throw new Error('Missing root containers in index.html');
    }
    this.gameContainer = gameContainer;
    this.uiRoot = uiRoot;
    this.splash = splash;

    window.addEventListener('keydown', this.onGlobalKeyDown, true);
    worldStore.on('spell-bar-edited', ({ spellBar }) => this.settingsSync.pushAccountState({ spellBar }));
    window.addEventListener('touchstart', () => this.enableTouchControls(), { passive: true });
    window.addEventListener('beforeunload', () => realtimeClient.disconnect());
    // Не ждём debounce, если вкладку сворачивают или закрывают: иначе последняя правка панели потеряется.
    window.addEventListener('pagehide', () => void this.settingsSync.flush());
    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState === 'hidden') void this.settingsSync.flush();
    });
    document.addEventListener('pointerdown', () => this.audio.unlock(), { once: true, capture: true });
    document.addEventListener('click', this.onGlobalClick, true);
  }

  async start(): Promise<void> {
    const [configResult, sessionResult] = await Promise.allSettled([
      api.getAuthConfig(),
      api.getSession(),
    ]);
    const configOk = configResult.status === 'fulfilled';
    const sessionOk = sessionResult.status === 'fulfilled';
    if (configOk) {
      this.authConfig = configResult.value;
    }
    let knownSession: SessionInfo | null | undefined;
    if (sessionOk) {
      knownSession = sessionResult.value;
      this.activeSession = sessionResult.value;
    }
    if (knownSession) {
      await this.enterGame({
        displayName: knownSession.displayName,
        preferredInstanceId: localStorage.getItem('hogsmeade.preferredInstance') ?? '',
      });
      return;
    }
    const serverReachable = configOk || sessionOk;
    const bootstrapFailed = !configOk || !sessionOk;
    this.showAuth('', knownSession, serverReachable, bootstrapFailed);
  }

  private showAuth(
    initialError = '',
    knownSession?: SessionInfo | null,
    serverReachable = true,
    bootstrapFailed = false,
  ): void {
    this.teardownGame();
    clear(this.uiRoot);
    const authRoot = document.createElement('div');
    this.uiRoot.append(authRoot);
    this.hideBootSplash();
    this.authScreen = new AuthScreen(authRoot, this.audio, (result) => {
      void this.enterGame(result);
    });
    void this.authScreen.show(
      initialError,
      knownSession,
      serverReachable,
      this.authConfig ?? undefined,
      bootstrapFailed,
    );
  }

  private async enterGame(auth: AuthResult): Promise<void> {
    const generation = ++this.gameGeneration;
    clear(this.uiRoot);
    worldStore.resetProgression();
    let profile: PlayerProfileDto;
    try {
      profile = await api.getPlayerProfile();
    } catch {
      this.showAuth('Не удалось загрузить профиль игрока. Проверьте соединение и попробуйте ещё раз.');
      return;
    }
    if (!profile.profileCompleted) {
      this.hideBootSplash();
      profile = await new Promise<PlayerProfileDto>((resolve) => {
        const profileRoot = document.createElement('div');
        this.uiRoot.append(profileRoot);
        new ProfileSetupScreen(profileRoot, this.audio, profile, resolve).show();
      });
    }
    auth.displayName = profile.displayName;
    if (this.activeSession) this.activeSession.displayName = profile.displayName;
    localStorage.setItem('hogsmeade.displayName', profile.displayName);
    clear(this.uiRoot);
    worldStore.preferredInstanceId = auth.preferredInstanceId;
    worldStore.displayName = auth.displayName;
    // Вход и создание персонажа работают в любой ориентации; альбомная нужна только игре.
    setLandscapeRequired(true);

    const hudRoot = document.createElement('div');
    const touchRoot = document.createElement('div');
    const modalRoot = document.createElement('div');
    this.touchRoot = touchRoot;
    this.uiRoot.append(hudRoot, touchRoot, modalRoot);

    this.duelPanel = new DuelPanel(modalRoot, this.audio);
    this.progressionModal = new ProgressionModal(modalRoot);
    this.menuModal = new MenuModal(modalRoot, this.settings, this.audio, {
      onApplySettings: (next) => {
        this.settingsSync.schedulePush(next);
      },
      onLogout: () => void this.logout(),
      onResumeMatch: () => this.minigames?.openMatch(),
    });
    this.minigames = new MinigamesHub(modalRoot, this.audio);
    this.mapModal = new MapModal(modalRoot);

    this.worldScene = new WorldScene(this.settings, this.audio, {
      isTouch: this.isTouch,
      onReady: (scene) => {
        const atlas = this.phaserGame?.registry.get('winterAtlas') as WinterAtlas;
        this.dialogue = new NpcDialogue(
          modalRoot,
          this.audio,
          () => this.economyModal?.open('shop'),
          () => {
            markTutorialDone();
            this.settingsSync.pushAccountState({ tutorialDone: true });
            const tutorialScene = scene as WorldScene & { completeTutorialNpc?: () => void };
            tutorialScene.completeTutorialNpc?.();
          },
        );
        this.economyModal = new EconomyModal(modalRoot, atlas, this.audio, {
          onConsumeEffect: (key, text, duration) => scene.playConsumeEffect(key, text, duration),
          settings: this.settings,
          settingsSync: this.settingsSync,
        });
        this.magicModal = new MagicModal(modalRoot);
        this.wardrobeModal = new WardrobeModal(modalRoot, atlas, this.audio, {
          settings: this.settings,
          settingsSync: this.settingsSync,
        });
        if (this.isTouch) {
          this.enableTouchControls();
        }
        // Отметки об обучении хранятся в аккаунте: ждём их, чтобы не показывать обучение повторно на новом устройстве.
        void this.accountStateReady.then(() => {
          if (this.gameGeneration !== generation || this.worldScene !== scene) return;
          if (!isTutorialDone()) {
            const tutorialScene = scene as WorldScene & { spawnTutorialNpc?: () => void };
            tutorialScene.spawnTutorialNpc?.();
            this.scheduleTutorialDialogue();
          }
          this.scheduleOnboardingHints(modalRoot);
        });
        this.clearSplashWait();
        if (realtimeClient.chunkCache.size > 0) {
          this.hideBootSplash();
        } else {
          // Keep the splash over the canvas until the first world chunk arrives
          // (with a fallback timeout so connection failures never trap the UI).
          this.unsubscribeFirstChunk = worldStore.on('chunk', () => {
            this.hideBootSplash();
          });
          this.splashHideTimer = window.setTimeout(() => {
            this.hideBootSplash();
          }, 1200);
        }
      },
      onInteractionTarget: (target) => {
        worldStore.interactionTarget = target ? { type: target.type, id: target.id, label: target.label } : null;
        this.hud?.setPrompt(target);
        this.touchControls?.setContextLabel(target ? (target.type === 'door' || target.type === 'exit' ? '🚪' : target.type === 'seat' ? '🪑' : 'E') : 'E');
      },
      onNpcDialogue: (npc) => this.dialogue?.open(npc),
      onEscape: () => this.handleEscape(),
      onToggleMap: () => this.mapModal?.open(),
      onToggleInventory: () => this.economyModal?.open('inventory'),
      onToggleSpellbook: () => this.magicModal?.open(),
    });

    const hud = new Hud(hudRoot, this.audio, {
      onOpenInventory: () => this.economyModal?.open('inventory'),
      onOpenShop: () => this.economyModal?.open('shop'),
      onOpenWardrobe: () => this.wardrobeModal?.open(),
      onOpenGames: () => this.minigames?.open(),
      onOpenMap: () => this.mapModal?.open(),
      onOpenSpells: () => this.magicModal?.open(),
      onOpenMenu: () => this.menuModal?.open(),
      onOpenPayments: () => {
        this.vkVotesModal?.open();
        this.yooKassaModal?.open();
        this.devMockModal?.open();
      },
      paymentsLabel: null,
      paymentsTestId: 'hud-payments',
      onInteract: () => this.worldScene?.performInteraction(),
    });
    this.hud = hud;
    hud.mount();
    hud.setTouchMode(this.isTouch);

    if (import.meta.env.DEV) {
      registerSceneDiagnosticsProvider(() => this.worldScene?.getSceneDiagnostics() ?? {});
    }
    this.phaserGame = new Phaser.Game(createPhaserGameConfig(
      this.gameContainer,
      this.settings,
      [new BootScene(profile), this.worldScene],
    ));

    realtimeClient.connect({ preferredInstanceId: auth.preferredInstanceId });
    this.hudTimer = window.setInterval(() => this.hud?.update(), 250);

    // Noncritical remote calls never block rendering or the realtime connection.
    this.accountStateReady = this.settingsSync.loadAfterLogin().then(() => undefined, () => undefined);

    void api.getWallet()
      .then((wallet) => {
        if (this.gameGeneration !== generation || this.hud !== hud) return;
        worldStore.updateWallet({
          galleons: BigInt(wallet.galleons),
          tickets: BigInt(wallet.tickets),
          version: BigInt(wallet.version),
          updatedServerTick: BigInt(wallet.updatedServerTick ?? 0),
        });
      })
      .catch(() => {
        // Wallet will also arrive over WebSocket WalletBalance.
      });

    void this.loadPaymentConfiguration(generation, hud, modalRoot).catch(() => {
      // Payment UI is best-effort; the game remains playable without it.
    });
  }

  private async loadPaymentConfiguration(
    generation: number,
    hud: Hud,
    modalRoot: HTMLElement,
  ): Promise<void> {
    const configPromise: Promise<AuthConfigDto> = this.authConfig
      ? Promise.resolve(this.authConfig)
      : api.getAuthConfig().catch(() => emptyAuthConfig());
    const sessionPromise: Promise<SessionInfo | null> = this.activeSession
      ? Promise.resolve(this.activeSession)
      : api.getSession().catch(() => null);
    const capabilitiesPromise = api.getPaymentCapabilities().catch(() => null);
    const [config, session, capabilities] = await Promise.all([
      configPromise,
      sessionPromise,
      capabilitiesPromise,
    ]);
    if (this.gameGeneration !== generation || this.hud !== hud) return;
    this.authConfig = config;
    if (session) {
      this.activeSession = session;
    }

    let paymentsLabel: string | null = null;
    let paymentsTestId = 'hud-payments';
    const launchedInVk = session?.vkMiniApp === true || hasVkLaunchParams();
    if (launchedInVk) {
      if (session?.vkMiniApp && config.vkMiniAppEnabled && capabilities?.vkVotesEnabled) {
        this.vkVotesModal = new VkVotesModal(modalRoot, this.audio);
        paymentsLabel = '💳 Голоса ВК';
        paymentsTestId = 'hud-vk-votes';
      }
    } else if (capabilities?.yookassaEnabled) {
      this.yooKassaModal = new YooKassaModal(modalRoot, this.audio);
      paymentsLabel = '💳 Купить галлеоны';
      paymentsTestId = 'hud-yookassa';
    } else if (config.devAuthEnabled) {
      this.devMockModal = new DevMockModal(modalRoot, this.audio);
      paymentsLabel = '💳 DEV MOCK';
      paymentsTestId = 'hud-devmock';
    }

    hud.setPayments(paymentsLabel, paymentsTestId);
    this.yooKassaModal?.resumePendingOrder();
  }

  private scheduleTutorialDialogue(): void {
    this.tutorialDialogueTimer = window.setTimeout(() => {
      this.tutorialDialogueTimer = 0;
      if (!this.uiRoot.isConnected) return;
      this.dialogue?.open(GUIDE_NPC);
    }, 800);
  }

  private scheduleOnboardingHints(modalRoot: HTMLElement): void {
    if (this.onboardingStarted || areHintsSeen()) return;
    this.onboardingStarted = true;
    const hints: OnboardingHintTarget[] = [
      { testId: 'hud-inventory', label: 'Инвентарь и товары лавки' },
      { testId: 'hud-games', label: 'Мини-игры и головоломки' },
      { testId: 'hud-map', label: 'Карта Хогсмида' },
      { testId: 'hud-wardrobe', label: 'Мантии, колпаки и мётлы' },
    ];
    if (this.isTouch) {
      hints.push({ testId: 'hud-fullscreen', label: 'Полноэкранный режим' });
    }
    this.onboardingTimer = window.setTimeout(() => {
      this.onboardingTimer = 0;
      // Never cover the profile setup flow or a torn-down UI.
      if (this.uiRoot.querySelector('[data-testid="profile-setup"]')) {
        this.onboardingStarted = false;
        return;
      }
      if (!modalRoot.isConnected) return;
      this.onboardingHints = new OnboardingHints(modalRoot, hints, () => {
        markHintsSeen();
        this.settingsSync.pushAccountState({ hintsSeen: true });
      });
      this.onboardingHints.start();
    }, 600);
  }

  private enableTouchControls(): void {
    if (this.touchControls || !this.worldScene || !this.touchRoot) return;
    this.touchControls = new TouchControls(this.touchRoot, this.worldScene.getInputController());
    this.touchControls.mount();
    this.hud?.setTouchMode(true);
  }

  private async logout(): Promise<void> {
    realtimeClient.disconnect();
    try {
      await this.settingsSync.flush();
      await api.logout();
    } catch {
      // Ignore network failure during logout.
    }
    this.settingsSync.reset();
    this.showAuth('', null, true);
  }

  private handleEscape(): void {
    if (this.progressionModal?.isOpen) { this.progressionModal.postpone(); return; }
    if (this.duelPanel?.closeTopModal()) return;
    if (this.minigames?.isOpen) { this.minigames.close(); return; }
    if (this.mapModal?.isOpen) { this.mapModal.close(); return; }
    if (this.vkVotesModal?.isOpen) { this.vkVotesModal.close(); return; }
    if (this.yooKassaModal?.isOpen) { this.yooKassaModal.close(); return; }
    if (this.devMockModal?.isOpen) { this.devMockModal.close(); return; }
    if (this.wardrobeModal?.isOpen) { this.wardrobeModal.close(); return; }
    if (this.economyModal?.isOpen) { this.economyModal.close(); return; }
    if (this.magicModal?.isOpen) { this.magicModal.close(); return; }
    if (this.menuModal?.isOpen) { this.menuModal.close(); return; }
    if (this.dialogue?.isOpen) { this.dialogue.close(); return; }
    this.menuModal?.open();
  }

  private onGlobalClick = (event: MouseEvent): void => {
    if (!isButtonClickTarget(event.target)) return;
    this.audio.unlock();
    this.audio.play('click');
  };

  private onGlobalKeyDown = (event: KeyboardEvent): void => {
    if (event.key !== 'Escape') return;
    const anyModalOpen = this.progressionModal?.isOpen || this.duelPanel?.isModalOpen || this.minigames?.isOpen || this.mapModal?.isOpen || this.vkVotesModal?.isOpen || this.yooKassaModal?.isOpen || this.devMockModal?.isOpen || this.wardrobeModal?.isOpen || this.economyModal?.isOpen || this.magicModal?.isOpen || this.menuModal?.isOpen || this.dialogue?.isOpen;
    if (anyModalOpen) {
      event.preventDefault();
      event.stopPropagation();
      this.handleEscape();
    }
  };

  private clearSplashWait(): void {
    if (this.splashHideTimer) {
      window.clearTimeout(this.splashHideTimer);
      this.splashHideTimer = 0;
    }
    if (this.unsubscribeFirstChunk) {
      this.unsubscribeFirstChunk();
      this.unsubscribeFirstChunk = null;
    }
  }

  private hideBootSplash(): void {
    this.clearSplashWait();
    this.splash.classList.add('is-hidden');
  }

  private teardownGame(): void {
    this.gameGeneration += 1;
    if (import.meta.env.DEV) registerSceneDiagnosticsProvider(null);
    setLandscapeRequired(false);
    this.clearSplashWait();
    if (this.hudTimer) {
      clearInterval(this.hudTimer);
      this.hudTimer = 0;
    }
    if (this.onboardingTimer) {
      window.clearTimeout(this.onboardingTimer);
      this.onboardingTimer = 0;
    }
    if (this.tutorialDialogueTimer) {
      window.clearTimeout(this.tutorialDialogueTimer);
      this.tutorialDialogueTimer = 0;
    }
    this.onboardingHints?.destroy();
    this.onboardingHints = null;
    this.onboardingStarted = false;
    this.minigames?.destroy();
    this.mapModal?.destroy();
    this.mapModal = null;
    this.devMockModal?.destroy();
    this.devMockModal = null;
    this.vkVotesModal?.destroy();
    this.vkVotesModal = null;
    this.yooKassaModal?.destroy();
    this.yooKassaModal = null;
    this.activeSession = null;
    this.economyModal?.destroy();
    this.magicModal?.destroy();
    this.magicModal = null;
    this.wardrobeModal?.destroy();
    this.wardrobeModal = null;
    this.menuModal?.destroy();
    this.duelPanel?.destroy();
    this.duelPanel = null;
    this.progressionModal?.destroy();
    this.progressionModal = null;
    worldStore.selfState = null;
    worldStore.resetProgression();
    worldStore.resetSpellBar();
    this.dialogue?.destroy();
    this.touchControls?.destroy();
    this.hud?.destroy();
    this.hud = null;
    this.phaserGame?.destroy(true);
    this.phaserGame = null;
    this.worldScene = null;
    clear(this.gameContainer);
  }
}

function emptyAuthConfig(): AuthConfigDto {
  return {
    yandexIdEnabled: false,
    vkIdEnabled: false,
    vkMiniAppEnabled: false,
    devAuthEnabled: false,
    phoneAuthEnabled: false,
    passwordAuthEnabled: false,
    captchaRequired: false,
  };
}

// Только dev-сервер Vite (e2e и локальная отладка): в production-сборку хук не попадает.
if (import.meta.env.DEV) {
  (window as unknown as Record<string, unknown>).__hogsmeade = {
    worldStore,
    realtimeClient,
    getDiagnostics,
  };
}

void initVkMiniApp();
registerServiceWorker();

new HogsmeadeApp().start().catch((error) => {
  console.error('[hogsmeade] fatal boot error', error);
  const splash = document.getElementById('boot-splash');
  if (splash) {
    splash.innerHTML = `<div class="error-text">Ошибка запуска клиента: ${error instanceof Error ? error.message : String(error)}</div>`;
  }
});
