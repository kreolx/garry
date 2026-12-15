export function hasVkLaunchParams(search: string = window.location.search): boolean {
  const params = new URLSearchParams(search.startsWith('?') ? search.slice(1) : search);
  return Boolean(
    params.get('vk_user_id')
    && params.get('vk_app_id')
    && params.get('sign'),
  );
}

export async function showVkOrderBox(item: string): Promise<void> {
  if (!item || item.length > 64) {
    throw new Error('Некорректный идентификатор товара VK Votes.');
  }
  const { default: bridge } = await import('@vkontakte/vk-bridge');
  await bridge.send('VKWebAppShowOrderBox', { type: 'item', item });
}
