import { api, ApiError, AuthConfigDto, SessionInfo } from '../net/http';
import { getVkLaunchParams, getVkMiniAppDisplayName } from '../net/vkMiniApp';
import { AudioManager } from '../audio/audio';
import { button, clear, createRulesLink, el } from './dom';

export interface AuthResult {
  displayName: string;
  preferredInstanceId: string;
}

const NAME_KEY = 'hogsmeade.displayName';
const INSTANCE_KEY = 'hogsmeade.preferredInstance';

const AUTH_ERROR_MESSAGES: Record<string, string> = {
  vk_state: 'Сессия входа VK ID истекла или не прошла проверку state. Попробуйте войти ещё раз.',
  vk_denied: 'Вход через VK ID отменён пользователем.',
  vk_exchange: 'Не удалось обменять код авторизации VK ID. Попробуйте позже.',
  vk_unavailable: 'Сервис VK ID временно недоступен. Попробуйте позже.',
  vk_profile: 'Не удалось подтвердить профиль VK ID.',
  yandex_state: 'Сессия входа Яндекс ID истекла или не прошла проверку state. Попробуйте войти ещё раз.',
  yandex_denied: 'Вход через Яндекс ID отменён пользователем.',
  yandex_exchange: 'Не удалось обменять код авторизации Яндекс ID. Попробуйте позже.',
  yandex_unavailable: 'Сервис Яндекс ID временно недоступен. Попробуйте позже.',
};

export class AuthScreen {
  private readonly root: HTMLElement;
  private readonly audio: AudioManager;
  private readonly onLogin: (result: AuthResult) => void;
  private session: SessionInfo | null = null;
  private knownSession: SessionInfo | null | undefined;
  private knownConfig: AuthConfigDto | null = null;
  private busy = false;
  private generation = 0;

  constructor(root: HTMLElement, audio: AudioManager, onLogin: (result: AuthResult) => void) {
    this.root = root;
    this.audio = audio;
    this.onLogin = onLogin;
  }

  async show(
    initialError = '',
    knownSession?: SessionInfo | null,
    serverReachable = true,
    knownConfig?: AuthConfigDto,
    bootstrapFailed = false,
  ): Promise<void> {
    this.knownSession = knownSession;
    this.knownConfig = knownConfig ?? null;
    await this.render(initialError, true, bootstrapFailed || !serverReachable);
  }

  private async render(initialError: string, handleUrlError: boolean, bootstrapFailed = false): Promise<void> {
    const generation = ++this.generation;
    clear(this.root);
    const screen = el('div', 'auth-screen');
    const card = el('div', 'auth-card');

    const emblem = el('div', 'auth-card__emblem', '❄');
    const title = el('h1', 'auth-card__title', 'Зимний Хогсмид');
    const subtitle = el('p', 'auth-card__subtitle', 'Многопользовательская зимняя деревня: снежки, таверны, лавки и мини-игры.');

    const statusRow = el('div', 'auth-status');
    statusRow.dataset.testid = 'auth-status';
    const statusDot = el('span', 'status-dot');
    const statusText = el('span', '', 'Проверка сервера…');
    statusRow.append(statusDot, statusText);

    const errorBox = el('div', 'error-text');
    errorBox.hidden = !initialError;
    errorBox.textContent = initialError;

    const infoBox = el('div', 'info-text');
    infoBox.hidden = true;

    const disclaimer = el(
      'div',
      'auth-disclaimer',
      'Фанатский некоммерческий прототип без официальной связи с правообладателями. Все текстуры, модели и звуки созданы процедурно специально для этого проекта. Сессия хранится только в HttpOnly-cookie; токены VK в браузере не сохраняются.',
    );

    const rulesLink = createRulesLink('rules-link auth-rules');
    rulesLink.dataset.testid = 'auth-rules';

    card.append(emblem, title, subtitle, statusRow, errorBox, infoBox, disclaimer, rulesLink);
    screen.append(card);
    this.root.append(screen);

    if (handleUrlError) {
      const urlError = new URLSearchParams(window.location.search).get('authError');
      if (urlError) {
        errorBox.hidden = false;
        errorBox.textContent = AUTH_ERROR_MESSAGES[urlError] ?? 'Не удалось войти.';
        const cleanUrl = new URL(window.location.href);
        cleanUrl.searchParams.delete('authError');
        window.history.replaceState(null, '', cleanUrl.pathname + cleanUrl.search + cleanUrl.hash);
      }
    }

    const showBootstrapFailure = (error?: unknown): void => {
      statusDot.className = 'status-dot status-dot--err';
      statusText.textContent = 'Сервер недоступен';
      errorBox.hidden = false;
      errorBox.textContent = error instanceof ApiError
        ? `Не удалось связаться с сервером: ${error.message}. Проверьте подключение к интернету и попробуйте ещё раз.`
        : 'Не удалось связаться с сервером. Проверьте подключение к интернету и попробуйте ещё раз.';
      const retryBtn = button('Повторить', 'btn btn--primary', () => {
        if (this.busy || generation !== this.generation) return;
        this.audio.unlock();
        void this.render('', false, false);
      });
      retryBtn.dataset.testid = 'auth-retry';
      retryBtn.style.width = '100%';
      retryBtn.style.marginTop = '8px';
      card.insertBefore(retryBtn, disclaimer);
    };

    // main.start already exhausted the automatic bootstrap attempt. Do not repeat
    // failed config/session requests until the user explicitly asks to retry.
    if (bootstrapFailed) {
      showBootstrapFailure();
      return;
    }

    const knownSession = this.knownSession;
    const knownConfig = this.knownConfig;
    const sessionPromise: Promise<{ ok: true; value: SessionInfo | null } | { ok: false; error: unknown }> =
      knownSession !== undefined
        ? Promise.resolve({ ok: true as const, value: knownSession })
        : api.getSession().then(
            (value) => ({ ok: true as const, value }),
            (error: unknown) => ({ ok: false as const, error }),
          );
    const configPromise: Promise<{ ok: true; value: AuthConfigDto } | { ok: false; error: unknown }> =
      knownConfig
        ? Promise.resolve({ ok: true as const, value: knownConfig })
        : api.getAuthConfig().then(
            (value) => ({ ok: true as const, value }),
            (error: unknown) => ({ ok: false as const, error }),
          );
    const [sessionResult, configResult] = await Promise.all([sessionPromise, configPromise]);
    if (generation !== this.generation) return;
    if (sessionResult.ok) this.knownSession = sessionResult.value;
    if (configResult.ok) this.knownConfig = configResult.value;
    this.session = sessionResult.ok ? sessionResult.value : null;

    if (!sessionResult.ok || !configResult.ok) {
      const error = !sessionResult.ok ? sessionResult.error : !configResult.ok ? configResult.error : undefined;
      showBootstrapFailure(error);
      return;
    }

    const config = configResult.value;

    const launchParams = getVkLaunchParams();

    if (launchParams && config.vkMiniAppEnabled === false) {
      statusDot.className = 'status-dot status-dot--err';
      statusText.textContent = 'VK Mini App не настроен на сервере';
      errorBox.hidden = false;
      errorBox.textContent = 'VK Mini App не настроен на сервере. Администратору нужно включить VkMiniApp:Enabled, AppId и Secret.';
      if (!this.session) {
        return;
      }
    }

    if (launchParams && config.vkMiniAppEnabled === true) {
      statusDot.className = 'status-dot status-dot--warn';
      statusText.textContent = 'Вход через VK Mini App…';
      disclaimer.hidden = true;
      try {
        const vkDisplayName = await getVkMiniAppDisplayName();
        const miniAppSession = await api.loginVkMiniApp(launchParams, vkDisplayName);
        const preferredInstanceId = storedPreferredInstanceId();
        localStorage.setItem(NAME_KEY, miniAppSession.displayName);
        this.onLogin({ displayName: miniAppSession.displayName, preferredInstanceId });
        return;
      } catch (error) {
        if (this.session?.vkMiniApp === true) {
          const preferredInstanceId = storedPreferredInstanceId();
          localStorage.setItem(NAME_KEY, this.session.displayName);
          this.onLogin({ displayName: this.session.displayName, preferredInstanceId });
          return;
        }
        statusDot.className = 'status-dot status-dot--err';
        statusText.textContent = 'Ошибка входа VK Mini App';
        errorBox.hidden = false;
        if (error instanceof ApiError && error.status === 404) {
          errorBox.textContent = 'VK Mini App отключён на сервере (VkMiniApp:Enabled/AppId/Secret).';
        } else if (error instanceof Error) {
          errorBox.textContent = `Ошибка входа VK Mini App: ${error.message}`;
        } else {
          errorBox.textContent = 'Ошибка входа VK Mini App: Не удалось подтвердить параметры запуска VK Mini App.';
        }
        disclaimer.hidden = false;
      }
    }

    if (this.session) {
      statusDot.className = 'status-dot status-dot--ok';
      statusText.textContent = `Активная сессия: ${this.session.displayName}`;
      const continueBtn = button(`Продолжить как ${this.session.displayName}`, 'btn btn--primary', () => {
        if (this.busy) return;
        this.audio.unlock();
        localStorage.setItem(NAME_KEY, this.session!.displayName);
        this.onLogin({ displayName: this.session!.displayName, preferredInstanceId: storedPreferredInstanceId() });
      });
      continueBtn.dataset.testid = 'auth-continue';
      continueBtn.style.width = '100%';
      continueBtn.style.marginTop = '8px';
      card.insertBefore(continueBtn, disclaimer);

      const switchBtn = button('Войти под другим аккаунтом', 'btn btn--ghost', async () => {
        switchBtn.disabled = true;
        try {
          await api.logout();
        } catch {
          // Ignore logout transport errors and reload auth screen.
        }
        this.session = null;
        continueBtn.remove();
        switchBtn.remove();
        statusDot.className = 'status-dot status-dot--warn';
        statusText.textContent = 'Требуется вход.';
        this.renderLoginMethods(card, disclaimer, config, errorBox);
      });
      switchBtn.style.width = '100%';
      switchBtn.style.marginTop = '8px';
      card.insertBefore(switchBtn, disclaimer);
      return;
    }

    statusDot.className = 'status-dot status-dot--warn';
    statusText.textContent = config.yandexIdEnabled || config.vkIdEnabled || config.passwordAuthEnabled || config.devAuthEnabled
      ? 'Сервер доступен. Требуется вход.'
      : 'Сервер доступен, но способы входа не настроены.';
    this.renderLoginMethods(card, disclaimer, config, errorBox);
  }

  private renderLoginMethods(
    card: HTMLElement,
    disclaimer: HTMLElement,
    config: AuthConfigDto,
    errorBox: HTMLElement,
  ): void {
    const primaryEnabled = config.yandexIdEnabled || config.vkIdEnabled;
    const useTabs = primaryEnabled && config.passwordAuthEnabled;

    if (useTabs) {
      const tabs = el('div', 'auth-tabs');
      tabs.setAttribute('role', 'tablist');
      tabs.dataset.testid = 'auth-tabs';

      const primaryTab = button(config.yandexIdEnabled ? 'Яндекс ID' : 'VK ID', 'auth-tab');
      primaryTab.setAttribute('role', 'tab');
      primaryTab.dataset.testid = 'auth-tab-yandex';

      const passwordTab = button('По логину и паролю', 'auth-tab');
      passwordTab.setAttribute('role', 'tab');
      passwordTab.dataset.testid = 'auth-tab-password';

      tabs.append(primaryTab, passwordTab);

      const primaryPanel = el('div', 'auth-tab-panel');
      primaryPanel.setAttribute('role', 'tabpanel');
      primaryPanel.dataset.testid = 'auth-panel-yandex';

      const passwordPanel = el('div', 'auth-tab-panel');
      passwordPanel.setAttribute('role', 'tabpanel');
      passwordPanel.dataset.testid = 'auth-panel-password';
      passwordPanel.hidden = true;

      const activateTab = (passwordActive: boolean): void => {
        primaryTab.classList.toggle('auth-tab--active', !passwordActive);
        passwordTab.classList.toggle('auth-tab--active', passwordActive);
        primaryTab.setAttribute('aria-selected', String(!passwordActive));
        passwordTab.setAttribute('aria-selected', String(passwordActive));
        primaryPanel.hidden = passwordActive;
        passwordPanel.hidden = !passwordActive;
        errorBox.hidden = true;
      };
      primaryTab.addEventListener('click', () => activateTab(false));
      passwordTab.addEventListener('click', () => activateTab(true));
      activateTab(false);

      card.insertBefore(tabs, disclaimer);
      card.insertBefore(primaryPanel, disclaimer);
      card.insertBefore(passwordPanel, disclaimer);

      const primaryBtn = this.createPrimaryButton(config);
      if (primaryBtn) primaryPanel.append(primaryBtn);
      passwordPanel.append(this.createPasswordAuth(errorBox));
    } else {
      const primaryBtn = this.createPrimaryButton(config);
      if (primaryBtn) card.insertBefore(primaryBtn, disclaimer);
      if (config.passwordAuthEnabled) {
        card.insertBefore(this.createPasswordAuth(errorBox), disclaimer);
      }
    }

    if (config.devAuthEnabled) {
      const nameField = el('div', 'field');
      const nameLabel = el('label', 'field__label', 'Имя волшебника (Dev Auth)');
      const nameInput = el('input', 'input') as HTMLInputElement;
      nameInput.type = 'text';
      nameInput.maxLength = 32;
      nameInput.placeholder = 'Например, Гарри или Снеговик';
      nameInput.autocomplete = 'off';
      nameInput.dataset.testid = 'auth-name';
      nameInput.value = localStorage.getItem(NAME_KEY) ?? '';
      nameField.append(nameLabel, nameInput);

      const loginBtn = button('Войти (Dev Auth)', 'btn btn--ghost', () => void this.submitDev(nameInput.value, errorBox, loginBtn));
      loginBtn.dataset.testid = 'auth-login';
      loginBtn.style.width = '100%';
      loginBtn.style.marginTop = '8px';
      nameInput.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') void this.submitDev(nameInput.value, errorBox, loginBtn);
      });

      card.insertBefore(nameField, disclaimer);
      card.insertBefore(loginBtn, disclaimer);
    }

    if (
      !config.yandexIdEnabled &&
      !config.vkIdEnabled &&
      !config.passwordAuthEnabled &&
      !config.devAuthEnabled &&
      !config.vkMiniAppEnabled
    ) {
      const hint = el(
        'div',
        'hint',
        'Способы входа не настроены на сервере. Откройте приложение внутри VK Mini App или включите Dev Auth в режиме разработки.',
      );
      card.insertBefore(hint, disclaimer);
    }
  }

  private createPrimaryButton(config: AuthConfigDto): HTMLButtonElement | null {
    if (config.yandexIdEnabled) {
      const yandexBtn = button('Войти через Яндекс ID', 'btn btn--primary btn--yandex', () => {
        this.audio.unlock();
        window.location.assign(`/api/auth/yandex/login?returnTo=${encodeURIComponent('/')}`);
      });
      yandexBtn.dataset.testid = 'auth-yandex-login';
      yandexBtn.style.width = '100%';
      yandexBtn.style.marginTop = '8px';
      return yandexBtn;
    }
    if (config.vkIdEnabled) {
      const vkBtn = button('Войти через VK ID', 'btn btn--primary btn--vk', () => {
        this.audio.unlock();
        window.location.assign(`/api/auth/vk/login?returnTo=${encodeURIComponent('/')}`);
      });
      vkBtn.dataset.testid = 'auth-vk-login';
      vkBtn.style.width = '100%';
      vkBtn.style.marginTop = '8px';
      return vkBtn;
    }
    return null;
  }

  private createPasswordAuth(errorBox: HTMLElement): HTMLElement {
    const container = el('div', 'password-auth');

    const loginField = el('div', 'field');
    const loginLabel = el('label', 'field__label', 'Логин');
    const loginInput = el('input', 'input') as HTMLInputElement;
    loginInput.type = 'text';
    loginInput.maxLength = 128;
    loginInput.autocomplete = 'username';
    loginInput.dataset.testid = 'auth-password-login';
    loginField.append(loginLabel, loginInput);

    const passwordField = el('div', 'field');
    const passwordLabel = el('label', 'field__label', 'Пароль');
    const passwordInput = el('input', 'input') as HTMLInputElement;
    passwordInput.type = 'password';
    passwordInput.maxLength = 256;
    passwordInput.autocomplete = 'current-password';
    passwordInput.dataset.testid = 'auth-password-password';
    passwordField.append(passwordLabel, passwordInput);

    const submitBtn = button('Войти по логину', 'btn btn--primary', () => {
      void this.submitPassword(loginInput, passwordInput, errorBox, submitBtn);
    });
    submitBtn.dataset.testid = 'auth-password-submit';
    submitBtn.style.width = '100%';
    submitBtn.style.marginTop = '8px';

    passwordInput.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') {
        void this.submitPassword(loginInput, passwordInput, errorBox, submitBtn);
      }
    });

    container.append(loginField, passwordField, submitBtn);
    return container;
  }

  private async submitPassword(
    loginInput: HTMLInputElement,
    passwordInput: HTMLInputElement,
    errorBox: HTMLElement,
    submitBtn: HTMLButtonElement,
  ): Promise<void> {
    if (this.busy) return;
    this.audio.unlock();
    this.audio.play('ui');
    errorBox.hidden = true;
    this.busy = true;
    submitBtn.disabled = true;
    submitBtn.textContent = 'Вход…';

    try {
      const result = await api.loginWithPassword(loginInput.value, passwordInput.value);
      const preferredInstanceId = storedPreferredInstanceId();
      localStorage.setItem(NAME_KEY, result.displayName);
      this.onLogin({ displayName: result.displayName, preferredInstanceId });
    } catch (error) {
      errorBox.hidden = false;
      if (error instanceof ApiError && error.status === 404) {
        errorBox.textContent = 'Вход по логину и паролю отключён на сервере.';
      } else if (error instanceof ApiError) {
        errorBox.textContent = error.message || 'Неверный логин или пароль.';
      } else if (error instanceof Error) {
        errorBox.textContent = error.message || 'Неверный логин или пароль.';
      } else {
        errorBox.textContent = 'Неверный логин или пароль.';
      }
      submitBtn.textContent = 'Войти по логину';
    } finally {
      submitBtn.disabled = false;
      this.busy = false;
    }
  }

  private async submitDev(
    rawName: string,
    errorBox: HTMLElement,
    loginBtn: HTMLButtonElement,
  ): Promise<void> {
    if (this.busy) return;
    this.audio.unlock();

    const displayName = rawName.trim() || 'DevWizard';
    const preferredInstanceId = storedPreferredInstanceId();
    this.busy = true;
    loginBtn.disabled = true;
    errorBox.hidden = true;
    loginBtn.textContent = 'Вход…';

    try {
      await api.devLogin(displayName);
      localStorage.setItem(NAME_KEY, displayName);
      this.onLogin({ displayName, preferredInstanceId });
    } catch (error) {
      errorBox.hidden = false;
      if (error instanceof ApiError && error.status === 404) {
        errorBox.textContent = 'Dev Auth отключён на сервере (нужны ASPNETCORE_ENVIRONMENT=Development и DevAuth:Enabled=true).';
      } else {
        errorBox.textContent = error instanceof Error ? error.message : 'Ошибка входа.';
      }
      loginBtn.disabled = false;
      loginBtn.textContent = 'Войти (Dev Auth)';
    } finally {
      this.busy = false;
    }
  }

  destroy(): void {
    this.generation += 1;
    clear(this.root);
  }
}

function storedPreferredInstanceId(): string {
  return (localStorage.getItem(INSTANCE_KEY) ?? '').trim();
}
