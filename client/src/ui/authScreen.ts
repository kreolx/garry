import { api, ApiError, AuthConfigDto, SessionInfo } from '../net/http';
import { getVkLaunchParams, getVkMiniAppDisplayName } from '../net/vkMiniApp';
import { AudioManager } from '../audio/audio';
import { button, clear, el } from './dom';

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

    const instanceField = el('div', 'field');
    const instanceLabel = el('label', 'field__label', 'ID экземпляра друга (необязательно)');
    const instanceInput = el('input', 'input') as HTMLInputElement;
    instanceInput.type = 'text';
    instanceInput.maxLength = 64;
    instanceInput.placeholder = 'Оставьте пустым для автоматического выбора';
    instanceInput.dataset.testid = 'auth-instance';
    instanceInput.value = localStorage.getItem(INSTANCE_KEY) ?? '';
    const instanceHint = el('div', 'hint', 'Чтобы оказаться в одном экземпляре, оба игрока должны ввести один и тот же ID. Если экземпляр заполнен (лимит 50), сервер предложит другой.');
    instanceField.append(instanceLabel, instanceInput, instanceHint);

    const disclaimer = el(
      'div',
      'auth-disclaimer',
      'Фанатский некоммерческий прототип без официальной связи с правообладателями. Все текстуры, модели и звуки созданы процедурно специально для этого проекта. Сессия хранится только в HttpOnly-cookie; токены VK в браузере не сохраняются.',
    );

    card.append(emblem, title, subtitle, statusRow, errorBox, infoBox, instanceField, disclaimer);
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

    let config: AuthConfigDto = { vkIdEnabled: false, vkMiniAppEnabled: false, devAuthEnabled: false };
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
      instanceField.hidden = true;
      disclaimer.hidden = true;
      try {
        const vkDisplayName = await getVkMiniAppDisplayName();
        const miniAppSession = await api.loginVkMiniApp(launchParams, vkDisplayName);
        const preferredInstanceId = instanceInput.value.trim();
        localStorage.setItem(NAME_KEY, miniAppSession.displayName);
        localStorage.setItem(INSTANCE_KEY, preferredInstanceId);
        this.onLogin({ displayName: miniAppSession.displayName, preferredInstanceId });
        return;
      } catch (error) {
        if (this.session?.vkMiniApp === true) {
          const preferredInstanceId = instanceInput.value.trim();
          localStorage.setItem(NAME_KEY, this.session.displayName);
          localStorage.setItem(INSTANCE_KEY, preferredInstanceId);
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
        instanceField.hidden = false;
        disclaimer.hidden = false;
      }
    }

    if (this.session) {
      statusDot.className = 'status-dot status-dot--ok';
      statusText.textContent = `Активная сессия: ${this.session.displayName}`;
      const continueBtn = button(`Продолжить как ${this.session.displayName}`, 'btn btn--primary', () => {
        if (this.busy) return;
        this.audio.unlock();
        this.audio.play('ui');
        localStorage.setItem(NAME_KEY, this.session!.displayName);
        localStorage.setItem(INSTANCE_KEY, instanceInput.value.trim());
        this.onLogin({ displayName: this.session!.displayName, preferredInstanceId: instanceInput.value.trim() });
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
        this.renderLoginMethods(card, disclaimer, config, instanceInput, errorBox);
      });
      switchBtn.style.width = '100%';
      switchBtn.style.marginTop = '8px';
      card.insertBefore(switchBtn, disclaimer);
      return;
    }

    statusDot.className = 'status-dot status-dot--warn';
    statusText.textContent = config.vkIdEnabled || config.devAuthEnabled
      ? 'Сервер доступен. Требуется вход.'
      : 'Сервер доступен, но способы входа не настроены.';
    this.renderLoginMethods(card, disclaimer, config, instanceInput, errorBox);
  }

  private renderLoginMethods(
    card: HTMLElement,
    disclaimer: HTMLElement,
    config: AuthConfigDto,
    instanceInput: HTMLInputElement,
    errorBox: HTMLElement,
  ): void {
    if (config.vkIdEnabled) {
      const vkBtn = button('Войти через VK ID', 'btn btn--primary btn--vk', () => {
        this.audio.unlock();
        this.audio.play('ui');
        localStorage.setItem(INSTANCE_KEY, instanceInput.value.trim());
        window.location.assign(`/api/auth/vk/login?returnTo=${encodeURIComponent('/')}`);
      });
      vkBtn.dataset.testid = 'auth-vk-login';
      vkBtn.style.width = '100%';
      vkBtn.style.marginTop = '8px';
      card.insertBefore(vkBtn, disclaimer);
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

      const loginBtn = button('Войти (Dev Auth)', 'btn btn--ghost', () => void this.submitDev(nameInput.value, instanceInput.value, errorBox, loginBtn));
      loginBtn.dataset.testid = 'auth-login';
      loginBtn.style.width = '100%';
      loginBtn.style.marginTop = '8px';
      nameInput.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') void this.submitDev(nameInput.value, instanceInput.value, errorBox, loginBtn);
      });

      card.insertBefore(nameField, disclaimer);
      card.insertBefore(loginBtn, disclaimer);
    }

    if (!config.vkIdEnabled && !config.devAuthEnabled && !config.vkMiniAppEnabled) {
      const hint = el('div', 'hint', 'Вход через VK ID не настроен на сервере. Откройте приложение внутри VK Mini App или включите Dev Auth в режиме разработки.');
      card.insertBefore(hint, disclaimer);
    }
  }

  private async submitDev(
    rawName: string,
    rawInstance: string,
    errorBox: HTMLElement,
    loginBtn: HTMLButtonElement,
  ): Promise<void> {
    if (this.busy) return;
    this.audio.unlock();
    this.audio.play('ui');

    const displayName = rawName.trim() || 'DevWizard';
    const preferredInstanceId = rawInstance.trim();
    this.busy = true;
    loginBtn.disabled = true;
    errorBox.hidden = true;
    loginBtn.textContent = 'Вход…';

    try {
      await api.devLogin(displayName);
      localStorage.setItem(NAME_KEY, displayName);
      localStorage.setItem(INSTANCE_KEY, preferredInstanceId);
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
    clear(this.root);
  }
}
