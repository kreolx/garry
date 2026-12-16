import { describe, expect, it } from 'vitest';
import { isButtonClickTarget } from './dom';

function targetWithButton(button: { disabled: boolean } | null): EventTarget {
  return {
    closest: (selector: string) => selector === 'button' ? button : null,
  } as unknown as EventTarget;
}

describe('isButtonClickTarget', () => {
  it('accepts nested content inside an enabled button', () => {
    expect(isButtonClickTarget(targetWithButton({ disabled: false }))).toBe(true);
  });

  it('ignores disabled buttons and clicks outside buttons', () => {
    expect(isButtonClickTarget(targetWithButton({ disabled: true }))).toBe(false);
    expect(isButtonClickTarget(targetWithButton(null))).toBe(false);
  });

  it('ignores non-element event targets', () => {
    expect(isButtonClickTarget(null)).toBe(false);
    expect(isButtonClickTarget({} as EventTarget)).toBe(false);
  });
});
