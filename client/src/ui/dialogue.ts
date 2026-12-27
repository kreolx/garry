import { InteractionKind } from '../generated/game';
import { NpcDescriptor } from '../generated/game';
import { realtimeClient } from '../net/connection';
import { worldStore } from '../game/worldStore';
import { AudioManager } from '../audio/audio';
import { TUTORIAL_STEPS } from '../game/tutorial';
import { button, clear, el } from './dom';

const DIALOGUES: Record<string, string[]> = {
  barkeeper: [
    'Добро пожаловать в тёплый очаг! У нас самое лучшее сливочное пиво в деревне — с густой пенной шапкой.',
    'На улице метель, а у нас камин всегда горит. Присаживайтесь за столик!',
    'Сливочное пиво стоит 5 галлеонов. Пена на усах — фирменный косметический эффект, держится полминуты!',
  ],
  shopkeeper: [
    'Заходите, не стесняйтесь! У нас согревающее какао, имбирные пряники и праздничные мантии.',
    'Билеты из мини-игр — отличный способ поддержать местных мастеров, но товары продаём за галлеоны.',
    'Каждая покупка защищена ключом идемпотентности: даже при плохой связи галлеоны не спишутся дважды.',
  ],
  resident: [
    'Добрый вечер! Если расчистите тропинку от сугробов (удерживайте правую кнопку мыши), соседи будут вам очень благодарны.',
    'На площади часто собираются желающие сыграть в Гобстоуны и Взрывающуюся шашку.',
    'Загляните в меню: там можно настроить качество графики и отключить звук.',
  ],
  patron: [
    'Я только что выиграл три билета в Гобстоуны! Главное — бить точно в угол лунки.',
    'В Взрывающейся шашке пара с фейерверком отнимает два очка. Память здесь важнее скорости.',
    'Слышали про шахматные задачи? Три неверных хода — и придётся начинать заново.',
  ],
  spell_teacher: [
    'Здесь за галлеоны можно выучить шуточные заклинания, чары урона и лечения. Уроки безопасны: галлеоны за одно заклинание не спишутся дважды.',
    'После обучения откройте книгу заклинаний клавишей B и выберите нужные чары.',
    'Заклинания урона и лечения влияют на здоровье: его максимум — 100. Если оно закончится, вы очнётесь в деревне ослабленным.',
  ],
  villager: [
    'Чтобы встретиться с другом, введите его ID экземпляра в меню.',
    'Снежки безвредны: попадания просто считаются над головой. Никакого урона, только зимнее веселье!',
    'Если связь прервётся, клиент сам переподключится и восстановит состояние мира.',
  ],
};

export class NpcDialogue {
  private readonly root: HTMLElement;
  private readonly audio: AudioManager;
  private readonly onOpenShop: () => void;
  private readonly onTutorialComplete?: () => void;
  private activeNpc: NpcDescriptor | null = null;
  private lineIndex = 0;
  private tutorialStepIndex = 0;
  private box: HTMLElement | null = null;
  private textNode: HTMLElement | null = null;
  private buyPending = false;

  constructor(root: HTMLElement, audio: AudioManager, onOpenShop: () => void, onTutorialComplete?: () => void) {
    this.root = root;
    this.audio = audio;
    this.onOpenShop = onOpenShop;
    this.onTutorialComplete = onTutorialComplete;
  }

  get isOpen(): boolean {
    return this.box !== null;
  }

  open(npc: NpcDescriptor): void {
    this.close();
    this.activeNpc = npc;
    this.lineIndex = 0;

    if (npc.role === 'guide') {
      this.openTutorial(npc);
      return;
    }

    const box = el('div', 'dialogue-box');
    box.setAttribute('role', 'dialog');
    box.setAttribute('aria-label', `Диалог с ${npc.displayName}`);
    box.append(el('div', 'dialogue-box__name', `${npc.displayName} · ${roleLabel(npc.role)}`));
    this.textNode = el('div', 'dialogue-box__text', this.nextLine());
    box.append(this.textNode);
    const actions = el('div', 'dialogue-box__actions');

    if (npc.role === 'shopkeeper' || npc.role === 'barkeeper') {
      const openShopBtn = button('🛒 Открыть лавку', 'btn btn--primary', () => {
        this.close();
        this.onOpenShop();
      });
      openShopBtn.dataset.testid = 'dialogue-open-shop';
      actions.append(openShopBtn);
    }

    if (npc.role === 'spell_teacher') {
      this.appendTeacherSpells(actions, npc);
    }

    actions.append(
      button('💬 Поговорить', 'btn btn--ghost', () => {
        this.lineIndex += 1;
        this.setLine(this.nextLine());
      }),
      button('Закрыть', 'btn btn--ghost', () => this.close()),
    );

    box.append(actions);
    this.box = box;
    this.root.append(box);
  }

  private openTutorial(npc: NpcDescriptor): void {
    this.tutorialStepIndex = 0;
    const box = el('div', 'dialogue-box');
    box.setAttribute('role', 'dialog');
    box.setAttribute('aria-label', `Диалог с ${npc.displayName}`);
    box.append(el('div', 'dialogue-box__name', `${npc.displayName} · ${roleLabel(npc.role)}`));
    this.textNode = el('div', 'dialogue-box__text');
    box.append(this.textNode);
    const actions = el('div', 'dialogue-box__actions');
    const nextBtn = button('Понятно', 'btn btn--primary', () => {
      this.tutorialStepIndex += 1;
      if (this.tutorialStepIndex >= TUTORIAL_STEPS.length) {
        this.onTutorialComplete?.();
        this.close();
        return;
      }
      this.renderTutorialStep();
    });
    nextBtn.dataset.testid = 'dialogue-tutorial-next';
    actions.append(nextBtn);
    box.append(actions);
    this.box = box;
    this.renderTutorialStep();
    this.root.append(box);
  }

  private renderTutorialStep(): void {
    if (!this.textNode) return;
    const step = TUTORIAL_STEPS[this.tutorialStepIndex];
    clear(this.textNode);
    if (!step) return;
    const title = el('strong', '', step.title);
    title.style.display = 'block';
    title.style.marginBottom = '4px';
    this.textNode.append(title, el('div', '', step.text));
  }

  private appendTeacherSpells(actions: HTMLElement, npc: NpcDescriptor): void {
    const spells = worldStore.magic?.spells.filter((spell) => spell.teacherId === npc.dialogueId) ?? [];
    const lessons = el('div', 'teacher-lessons');
    for (const spell of spells) {
      const learnBtn = button(
        spell.learned ? `${spell.iconKey} ${spell.name} · выучено` : `${spell.iconKey} ${spell.name} · ${spell.priceGalleons} гал.`,
        'btn btn--sm teacher-lesson',
        async () => {
          if (this.buyPending || spell.learned) return;
          this.buyPending = true;
          learnBtn.disabled = true;
          learnBtn.textContent = `${spell.iconKey} ${spell.name} · обучение…`;
          try {
            const result = await realtimeClient.requestInteraction(npc.npcId, InteractionKind.LEARN_SPELL, spell.spellId);
            this.setLine(result.message);
            if (result.success) {
              this.audio.play('purchase');
              spell.learned = true;
              learnBtn.textContent = `${spell.iconKey} ${spell.name} · выучено`;
            } else {
              learnBtn.disabled = false;
              learnBtn.textContent = `${spell.iconKey} ${spell.name} · ${spell.priceGalleons} гал.`;
            }
          } catch (error) {
            this.setLine(error instanceof Error ? error.message : 'Сервер не ответил. Попробуйте ещё раз.');
            learnBtn.disabled = false;
            learnBtn.textContent = `${spell.iconKey} ${spell.name} · ${spell.priceGalleons} гал.`;
          } finally {
            this.buyPending = false;
          }
        },
      );
      learnBtn.disabled = spell.learned;
      learnBtn.title = spell.description;
      learnBtn.dataset.testid = `learn-${spell.spellId}`;
      lessons.append(learnBtn);
    }
    if (spells.length === 0) {
      lessons.append(el('div', 'hint', 'Список уроков появится после загрузки книги заклинаний.'));
    }
    actions.append(lessons);
  }

  close(): void {
    this.box?.remove();
    this.box = null;
    this.textNode = null;
    this.activeNpc = null;
  }

  private nextLine(): string {
    const npc = this.activeNpc;
    if (!npc) return '';
    const lines = DIALOGUES[npc.role] ?? DIALOGUES.villager;
    const offset = npc.dialogueId.length % lines.length;
    return lines[(this.lineIndex + offset) % lines.length];
  }

  private setLine(text: string): void {
    if (this.textNode) this.textNode.textContent = text;
  }

  destroy(): void {
    this.close();
    clear(this.root);
    void worldStore;
  }
}

function roleLabel(role: string): string {
  switch (role) {
    case 'barkeeper': return 'Хозяин таверны';
    case 'shopkeeper': return 'Торговец';
    case 'resident': return 'Житель';
    case 'patron': return 'Посетитель';
    case 'spell_teacher': return 'Профессор заклинаний';
    case 'guide': return 'Наставник';
    default: return 'Житель деревни';
  }
}
