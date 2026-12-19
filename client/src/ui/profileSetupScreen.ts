import { AudioManager } from '../audio/audio';
import { HOUSES } from '../game/profile';
import { api, ApiError, type PlayerProfileDto } from '../net/http';
import { button, clear, el } from './dom';

export class ProfileSetupScreen {
  private readonly root: HTMLElement;
  private readonly audio: AudioManager;
  private readonly profile: PlayerProfileDto;
  private readonly onComplete: (profile: PlayerProfileDto) => void;
  private gender: 'female' | 'male';
  private faculty: string;
  private busy = false;

  constructor(
    root: HTMLElement,
    audio: AudioManager,
    profile: PlayerProfileDto,
    onComplete: (profile: PlayerProfileDto) => void,
  ) {
    this.root = root;
    this.audio = audio;
    this.profile = profile;
    this.onComplete = onComplete;
    this.gender = profile.gender === 'male' ? 'male' : 'female';
    this.faculty = profile.faculty || HOUSES[0].id;
  }

  show(): void {
    clear(this.root);
    const screen = el('div', 'auth-screen');
    const card = el('div', 'auth-card profile-card');
    card.dataset.testid = 'profile-setup';
    card.append(
      el('div', 'auth-card__emblem', '🪄'),
      el('h1', 'auth-card__title', 'Создание волшебника'),
      el('p', 'auth-card__subtitle', 'Выберите модель и факультет. От факультета зависят цвет одежды и первые заклинания.'),
    );

    const nameField = el('div', 'field');
    const nameLabel = el('label', 'field__label', 'Никнейм');
    const nameInput = el('input', 'input') as HTMLInputElement;
    nameInput.maxLength = 64;
    nameInput.value = this.profile.displayName;
    nameInput.dataset.testid = 'profile-name';
    nameField.append(nameLabel, nameInput);
    card.append(nameField);

    const genderLabel = el('div', 'field__label', 'Модель персонажа');
    const genderRow = el('div', 'profile-choice-row');
    const femaleButton = button('Ведьма', 'btn profile-choice', () => {
      this.gender = 'female';
      updateGender();
    });
    femaleButton.dataset.testid = 'profile-gender-female';
    const maleButton = button('Волшебник', 'btn profile-choice', () => {
      this.gender = 'male';
      updateGender();
    });
    maleButton.dataset.testid = 'profile-gender-male';
    genderRow.append(femaleButton, maleButton);
    card.append(genderLabel, genderRow);

    const updateGender = (): void => {
      femaleButton.classList.toggle('is-active', this.gender === 'female');
      maleButton.classList.toggle('is-active', this.gender === 'male');
      femaleButton.setAttribute('aria-pressed', String(this.gender === 'female'));
      maleButton.setAttribute('aria-pressed', String(this.gender === 'male'));
    };
    updateGender();

    card.append(el('div', 'field__label', 'Факультет'));
    const houseGrid = el('div', 'profile-houses');
    const houseButtons = new Map<string, HTMLButtonElement>();
    const spellSummary = el('div', 'profile-spell-summary');
    spellSummary.dataset.testid = 'profile-house-spells';
    const updateHouse = (): void => {
      for (const house of HOUSES) {
        const houseButton = houseButtons.get(house.id)!;
        houseButton.classList.toggle('is-active', house.id === this.faculty);
        houseButton.setAttribute('aria-pressed', String(house.id === this.faculty));
      }
      const selected = HOUSES.find((house) => house.id === this.faculty)!;
      spellSummary.replaceChildren(
        el('div', 'profile-spell-line', `Атака: ${selected.attack.name}`),
        el('div', 'profile-spell-line', `Защита: ${selected.protection.name}`),
        el('div', 'profile-spell-line', `Лечение: ${selected.healing.name}`),
      );
    };
    for (const house of HOUSES) {
      const houseButton = button('', 'profile-house', () => {
        if (this.profile.faculty) return;
        this.faculty = house.id;
        updateHouse();
      });
      houseButton.dataset.testid = `profile-faculty-${house.id}`;
      houseButton.disabled = Boolean(this.profile.faculty && this.profile.faculty !== house.id);
      const marker = el('span', 'profile-house__marker');
      marker.style.backgroundColor = house.color;
      houseButton.append(marker, el('span', 'profile-house__name', house.name));
      houseButtons.set(house.id, houseButton);
      houseGrid.append(houseButton);
    }
    updateHouse();
    card.append(houseGrid, spellSummary, el('p', 'hint', 'Факультет нельзя изменить после подтверждения.'));

    const errorBox = el('div', 'error-text');
    errorBox.hidden = true;
    errorBox.dataset.testid = 'profile-error';
    const submit = button('Начать обучение', 'btn btn--primary profile-submit', async () => {
      if (this.busy) return;
      this.audio.unlock();
      this.busy = true;
      submit.disabled = true;
      errorBox.hidden = true;
      try {
        const result = await api.savePlayerProfile({
          displayName: nameInput.value,
          gender: this.gender,
          faculty: this.faculty,
        });
        this.onComplete(result.profile);
      } catch (error) {
        errorBox.hidden = false;
        errorBox.textContent = error instanceof ApiError && error.status === 409
          ? 'Факультет уже выбран и не может быть изменён.'
          : error instanceof Error ? error.message : 'Не удалось сохранить профиль.';
        this.busy = false;
        submit.disabled = false;
      }
    });
    submit.dataset.testid = 'profile-submit';
    nameInput.addEventListener('keydown', (event) => {
      if (event.key === 'Enter') submit.click();
    });
    card.append(errorBox, submit);
    screen.append(card);
    this.root.append(screen);
    nameInput.focus();
  }
}
