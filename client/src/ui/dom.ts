export function el<K extends keyof HTMLElementTagNameMap>(
  tag: K,
  className = '',
  text = '',
): HTMLElementTagNameMap[K] {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text) node.textContent = text;
  return node;
}

export function button(
  label: string,
  className = 'btn',
  onClick?: (event: MouseEvent) => void,
): HTMLButtonElement {
  const node = el('button', className, label);
  node.type = 'button';
  if (onClick) node.addEventListener('click', onClick);
  return node;
}

export function createRulesLink(
  className = 'rules-link',
  label = 'Правила игры и публичная оферта',
): HTMLAnchorElement {
  const link = el('a', className, label);
  link.href = '/rules';
  link.target = '_blank';
  link.rel = 'noopener noreferrer';
  return link;
}

export function isButtonClickTarget(target: EventTarget | null): boolean {
  if (!target || typeof (target as Element).closest !== 'function') return false;
  const button = (target as Element).closest('button') as HTMLButtonElement | null;
  return Boolean(button && !button.disabled);
}

export function clear(node: HTMLElement): void {
  while (node.firstChild) node.removeChild(node.firstChild);
}

export function formatNumber(value: bigint | number): string {
  const num = typeof value === 'bigint' ? (value > BigInt(Number.MAX_SAFE_INTEGER) ? Number.MAX_SAFE_INTEGER : Number(value)) : value;
  return new Intl.NumberFormat('ru-RU').format(num);
}

export function formatDuration(ms: number): string {
  const totalSec = Math.max(0, Math.ceil(ms / 1000));
  const min = Math.floor(totalSec / 60);
  const sec = totalSec % 60;
  return `${min}:${sec.toString().padStart(2, '0')}`;
}

export function setHidden(node: HTMLElement, hidden: boolean): void {
  node.hidden = hidden;
  node.setAttribute('aria-hidden', hidden ? 'true' : 'false');
}
