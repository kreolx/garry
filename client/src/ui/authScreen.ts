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
};

export class AuthScreen {
  private readonly root: HTMLElement;
  private readonly audio: AudioManager;
  private readonly onLogin: (result: AuthResult) => void;
  private session: SessionInfo | null = null;
  private busy = false;
  private phoneResendTimer = 0;
  private phoneCaptchaToken = 0;

  constructor(root: HTMLElement, audio: AudioManager, onLogin: (result: AuthResult) => void) {
    this.root = root;
    this.audio = audio;
    this.onLogin = onLogin;
  }

  async show(initialError = '', knownSession?: SessionInfo | null, serverReachable = true): Promise<void> {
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

    const urlError = new URLSearchParams(window.location.search).get('authError');
    if (urlError) {
      errorBox.hidden = false;
      errorBox.textContent = AUTH_ERROR_MESSAGES[urlError] ?? 'Не удалось войти через VK ID.';
      const cleanUrl = new URL(window.location.href);
      cleanUrl.searchParams.delete('authError');
      window.history.replaceState(null, '', cleanUrl.pathname + cleanUrl.search + cleanUrl.hash);
    }

    let config: AuthConfigDto = {
      vkIdEnabled: false,
      vkMiniAppEnabled: false,
      devAuthEnabled: false,
      phoneAuthEnabled: false,
      passwordAuthEnabled: false,
      captchaRequired: false,
    };
    try {
      this.session = knownSession !== undefined ? knownSession : await api.getSession();
      config = await api.getAuthConfig();
      if (!serverReachable && knownSession === null) {
        throw new ApiError(0, 'network error');
      }
    } catch (error) {
      statusDot.className = 'status-dot status-dot--err';
      statusText.textContent = 'Сервер недоступен';
      errorBox.hidden = false;
      errorBox.textContent = error instanceof ApiError
        ? `Не удалось связаться с сервером: ${error.message}. Запустите backend (порт 8080) и обновите страницу.`
        : 'Не удалось проверить сессию.';
      return;
    }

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
    statusText.textContent = config.vkIdEnabled || config.passwordAuthEnabled || config.devAuthEnabled || config.phoneAuthEnabled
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
    this.clearPhoneTimers();

    if (config.vkIdEnabled) {
      const vkBtn = button('Войти через VK ID', 'btn btn--primary btn--vk', () => {
        this.audio.unlock();
        window.location.assign(`/api/auth/vk/login?returnTo=${encodeURIComponent('/')}`);
      });
      vkBtn.dataset.testid = 'auth-vk-login';
      vkBtn.style.width = '100%';
      vkBtn.style.marginTop = '8px';
      card.insertBefore(vkBtn, disclaimer);
    }

    let passwordPanel: HTMLElement | null = null;
    let phonePanel: HTMLElement | null = null;
    if (config.phoneAuthEnabled || config.passwordAuthEnabled) {
      const tabsContainer = el('div', 'auth-tabs');
      tabsContainer.dataset.testid = 'auth-tabs';
      tabsContainer.setAttribute('role', 'tablist');

      const tabButtons = new Map<'phone' | 'password', HTMLButtonElement>();
      const tabPanels = new Map<'phone' | 'password', HTMLElement>();

      const activateTab = (kind: 'phone' | 'password', clearError = true): void => {
        for (const [key, tab] of tabButtons) {
          const active = key === kind;
          tab.classList.toggle('auth-tab--active', active);
          tab.setAttribute('aria-selected', active ? 'true' : 'false');
        }
        for (const [key, panel] of tabPanels) {
          panel.hidden = key !== kind;
        }
        if (clearError) {
          errorBox.hidden = true;
        }
      };

      const makeTab = (kind: 'phone' | 'password', label: string, testid: string): HTMLButtonElement => {
        const tab = el('button', 'auth-tab', label) as HTMLButtonElement;
        tab.type = 'button';
        tab.setAttribute('role', 'tab');
        tab.dataset.testid = testid;
        tab.addEventListener('click', () => activateTab(kind));
        return tab;
      };

      const makePanel = (testid: string): HTMLElement => {
        const panel = el('div', 'auth-tab-panel');
        panel.setAttribute('role', 'tabpanel');
        panel.dataset.testid = testid;
        return panel;
      };

      if (config.phoneAuthEnabled) {
        const tab = makeTab('phone', 'По номеру телефона', 'auth-tab-phone');
        const panel = makePanel('auth-panel-phone');
        tabButtons.set('phone', tab);
        tabPanels.set('phone', panel);
        tabsContainer.append(tab);
      }
      if (config.passwordAuthEnabled) {
        const tab = makeTab('password', 'По логину и паролю', 'auth-tab-password');
        const panel = makePanel('auth-panel-password');
        tabButtons.set('password', tab);
        tabPanels.set('password', panel);
        tabsContainer.append(tab);
      }

      card.insertBefore(tabsContainer, disclaimer);
      phonePanel = tabPanels.get('phone') ?? null;
      passwordPanel = tabPanels.get('password') ?? null;
      if (phonePanel) card.insertBefore(phonePanel, disclaimer);
      if (passwordPanel) card.insertBefore(passwordPanel, disclaimer);

      activateTab(config.phoneAuthEnabled ? 'phone' : 'password', false);
    }

    if (config.passwordAuthEnabled) {
      const passwordAuth = el('div', 'password-auth');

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

      const submitBtn = button('Войти по логину', 'btn btn--primary', () => void submitPassword());
      submitBtn.dataset.testid = 'auth-password-submit';
      submitBtn.style.width = '100%';
      submitBtn.style.marginTop = '8px';

      const submitPassword = async (): Promise<void> => {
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
          return;
        } catch (error) {
          errorBox.hidden = false;
          if (error instanceof ApiError && error.status === 404) {
            errorBox.textContent = 'Вход по логину и паролю отключён на сервере.';
          } else if (error instanceof ApiError) {
            errorBox.textContent = error.message || 'Неверный логин или пароль.';
          } else {
            errorBox.textContent = error instanceof Error && error.message
              ? error.message
              : 'Не удалось войти.';
          }
          submitBtn.disabled = false;
          submitBtn.textContent = 'Войти по логину';
        } finally {
          this.busy = false;
        }
      };

      passwordInput.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') void submitPassword();
      });

      passwordAuth.append(loginField, passwordField, submitBtn);
      if (passwordPanel) {
        passwordPanel.append(passwordAuth);
      } else {
        card.insertBefore(passwordAuth, disclaimer);
      }
    }

    if (config.phoneAuthEnabled) {
      const phoneAuth = el('div', 'phone-auth');

      const phoneField = el('div', 'field');
      const phoneLabel = el('label', 'field__label', 'Номер телефона');
      const phoneInput = el('input', 'input') as HTMLInputElement;
      phoneInput.type = 'tel';
      phoneInput.placeholder = '+7 999 123-45-67';
      phoneInput.autocomplete = 'tel';
      phoneInput.dataset.testid = 'auth-phone';
      phoneField.append(phoneLabel, phoneInput);

      const captchaField = el('div', 'field');
      const captchaLabel = el('label', 'field__label', 'Код с картинки');
      const captchaRow = el('div', 'captcha-row');
      const captchaImage = el('img', 'captcha-image') as HTMLImageElement;
      captchaImage.alt = 'Проверочный код с картинки';
      captchaImage.dataset.testid = 'auth-phone-captcha-image';
      const captchaRefreshBtn = button('Обновить капчу', 'btn btn--sm btn--ghost', () => void loadCaptcha());
      captchaRefreshBtn.dataset.testid = 'auth-phone-captcha-refresh';
      captchaRow.append(captchaImage, captchaRefreshBtn);
      const captchaInput = el('input', 'input') as HTMLInputElement;
      captchaInput.type = 'text';
      captchaInput.inputMode = 'text';
      captchaInput.maxLength = 8;
      captchaInput.autocomplete = 'off';
      captchaInput.dataset.testid = 'auth-phone-captcha';
      captchaField.append(captchaLabel, captchaRow, captchaInput);

      let captchaId = '';
      const loadCaptcha = async (): Promise<void> => {
        const token = ++this.phoneCaptchaToken;
        captchaInput.value = '';
        try {
          const captcha = await api.getPhoneCaptcha();
          if (token !== this.phoneCaptchaToken) return;
          captchaId = captcha.captchaId;
          captchaImage.src = captcha.image;
        } catch (error) {
          if (token !== this.phoneCaptchaToken) return;
          captchaId = '';
          errorBox.hidden = false;
          errorBox.textContent = formatPhoneAuthError(error, 'Не удалось загрузить капчу. Попробуйте обновить.');
        }
      };
      captchaImage.addEventListener('click', () => void loadCaptcha());

      const sendBtn = button('Получить код', 'btn btn--ghost', () => void sendCode());
      sendBtn.dataset.testid = 'auth-phone-send';
      sendBtn.style.width = '100%';
      sendBtn.style.marginTop = '8px';

      const phoneStatus = el('div', 'hint');
      phoneStatus.dataset.testid = 'auth-phone-status';
      phoneStatus.hidden = true;

      const codeSection = el('div', 'phone-auth__code');
      codeSection.hidden = true;
      const codeField = el('div', 'field');
      const codeLabel = el('label', 'field__label', 'Код из SMS');
      const codeInput = el('input', 'input') as HTMLInputElement;
      codeInput.type = 'text';
      codeInput.inputMode = 'numeric';
      codeInput.maxLength = 6;
      codeInput.autocomplete = 'one-time-code';
      codeInput.dataset.testid = 'auth-phone-code';
      codeField.append(codeLabel, codeInput);
      const verifyBtn = button('Войти по коду', 'btn btn--primary', () => void verifyCode());
      verifyBtn.dataset.testid = 'auth-phone-verify';
      verifyBtn.style.width = '100%';
      verifyBtn.style.marginTop = '8px';
      codeSection.append(codeField, verifyBtn);

      phoneAuth.append(phoneField, captchaField, sendBtn, phoneStatus, codeSection);

      const startResendCountdown = (seconds: number): void => {
        if (this.phoneResendTimer) {
          window.clearInterval(this.phoneResendTimer);
          this.phoneResendTimer = 0;
        }
        let remaining = Math.max(0, Math.ceil(seconds));
        if (remaining <= 0) {
          sendBtn.disabled = false;
          sendBtn.textContent = 'Получить код';
          return;
        }
        sendBtn.disabled = true;
        sendBtn.textContent = `Повторить через ${remaining} с`;
        this.phoneResendTimer = window.setInterval(() => {
          remaining -= 1;
          if (remaining <= 0) {
            if (this.phoneResendTimer) {
              window.clearInterval(this.phoneResendTimer);
              this.phoneResendTimer = 0;
            }
            sendBtn.disabled = false;
            sendBtn.textContent = 'Получить код';
            return;
          }
          sendBtn.textContent = `Повторить через ${remaining} с`;
        }, 1000);
      };

      const sendCode = async (): Promise<void> => {
        if (this.busy || sendBtn.disabled) return;
        this.audio.unlock();
        this.audio.play('ui');
        errorBox.hidden = true;
        this.busy = true;
        sendBtn.disabled = true;
        sendBtn.textContent = 'Отправка…';
        try {
          const result = await api.sendPhoneCode(
            phoneInput.value.trim(),
            captchaId,
            captchaInput.value.trim(),
          );
          codeSection.hidden = false;
          phoneStatus.hidden = false;
          phoneStatus.textContent = `Код отправлен. Код действует ${result.expiresInSeconds} с, повторно запросить можно через ${result.resendAfterSeconds} с.`;
          startResendCountdown(result.resendAfterSeconds);
        } catch (error) {
          errorBox.hidden = false;
          errorBox.textContent = formatPhoneAuthError(error, 'Не удалось отправить код. Попробуйте ещё раз.');
          sendBtn.disabled = false;
          sendBtn.textContent = 'Получить код';
          void loadCaptcha();
        } finally {
          this.busy = false;
        }
      };

      const verifyCode = async (): Promise<void> => {
        if (this.busy || verifyBtn.disabled) return;
        this.audio.unlock();
        this.audio.play('ui');
        errorBox.hidden = true;
        this.busy = true;
        verifyBtn.disabled = true;
        verifyBtn.textContent = 'Вход…';
        try {
          const result = await api.verifyPhoneCode(phoneInput.value.trim(), codeInput.value.trim());
          const preferredInstanceId = storedPreferredInstanceId();
          localStorage.setItem(NAME_KEY, result.displayName);
          this.onLogin({ displayName: result.displayName, preferredInstanceId });
          return;
        } catch (error) {
          errorBox.hidden = false;
          errorBox.textContent = formatPhoneAuthError(error, 'Не удалось войти по коду.');
          verifyBtn.disabled = false;
          verifyBtn.textContent = 'Войти по коду';
          const code = extractPhoneErrorCode(error);
          if (code === 'code_expired' || code === 'too_many_attempts') {
            codeInput.value = '';
            phoneStatus.hidden = false;
            phoneStatus.textContent = code === 'code_expired'
              ? 'Срок действия кода истёк. Запросите новый код.'
              : 'Слишком много попыток. Запросите новый код.';
          }
        } finally {
          this.busy = false;
        }
      };

      codeInput.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') void verifyCode();
      });

      if (phonePanel) {
        phonePanel.append(phoneAuth);
      } else {
        card.insertBefore(phoneAuth, disclaimer);
      }
      void loadCaptcha();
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

    if (!config.vkIdEnabled && !config.passwordAuthEnabled && !config.devAuthEnabled && !config.vkMiniAppEnabled && !config.phoneAuthEnabled) {
      const hint = el('div', 'hint', 'Вход через VK ID не настроен на сервере. Откройте приложение внутри VK Mini App или включите Dev Auth в режиме разработки.');
      card.insertBefore(hint, disclaimer);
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

  private clearPhoneTimers(): void {
    if (this.phoneResendTimer) {
      window.clearInterval(this.phoneResendTimer);
      this.phoneResendTimer = 0;
    }
    this.phoneCaptchaToken += 1;
  }

  destroy(): void {
    this.clearPhoneTimers();
    clear(this.root);
  }
}

function storedPreferredInstanceId(): string {
  return (localStorage.getItem(INSTANCE_KEY) ?? '').trim();
}

function formatPhoneAuthError(error: unknown, fallback: string): string {
  if (error instanceof ApiError) {
    const base = error.message || fallback;
    if (error.status === 429 && error.retryAfterSeconds) {
      return `${base} Повторите через ${error.retryAfterSeconds} с.`;
    }
    return base;
  }
  if (error instanceof Error && error.message) {
    return error.message;
  }
  return fallback;
}

function extractPhoneErrorCode(error: unknown): string {
  if (!(error instanceof ApiError)) return '';
  const body = typeof error.body === 'object' && error.body !== null
    ? error.body as Record<string, unknown>
    : undefined;
  if (typeof body?.error === 'string') return body.error;
  if (typeof error.code === 'string') return error.code;
  return '';
}
