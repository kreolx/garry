import { describe, expect, it } from 'vitest';
import { getVkLaunchParams, getVkMiniAppDisplayName, initVkMiniApp } from './vkMiniApp';

describe('getVkLaunchParams', () => {
  it('returns query params without leading ? when required params are present', () => {
    const search = '?vk_user_id=123&vk_app_id=54967881&sign=abc';
    expect(getVkLaunchParams(search, '')).toBe('vk_user_id=123&vk_app_id=54967881&sign=abc');
  });

  it('returns hash params without leading # when query has none', () => {
    const hash = '#vk_user_id=123&vk_app_id=54967881&sign=abc';
    expect(getVkLaunchParams('', hash)).toBe('vk_user_id=123&vk_app_id=54967881&sign=abc');
  });

  it('returns empty string when required params or sign are missing', () => {
    expect(getVkLaunchParams('?vk_user_id=123&vk_app_id=54967881', '')).toBe('');
    expect(getVkLaunchParams('?vk_user_id=123&sign=abc', '')).toBe('');
    expect(getVkLaunchParams('', '#vk_app_id=54967881&sign=abc')).toBe('');
    expect(getVkLaunchParams('', '')).toBe('');
  });

  it('prefers query params over hash when both are valid', () => {
    const search = '?vk_user_id=1&vk_app_id=2&sign=query-sign';
    const hash = '#vk_user_id=9&vk_app_id=8&sign=hash-sign';
    expect(getVkLaunchParams(search, hash)).toBe('vk_user_id=1&vk_app_id=2&sign=query-sign');
  });
});

describe('initVkMiniApp', () => {
  it('resolves without loading bridge when launch params are absent', async () => {
    await expect(initVkMiniApp()).resolves.toBeUndefined();
  });
});

describe('getVkMiniAppDisplayName', () => {
  it('resolves to empty string when launch params are absent', async () => {
    await expect(getVkMiniAppDisplayName()).resolves.toBe('');
  });
});
