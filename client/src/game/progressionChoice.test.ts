import { describe, expect, it } from 'vitest';
import { ProgressionChoiceSession } from './progressionChoice';

const OFFER_1 = 'offer-1';
const OFFER_2 = 'offer-2';
const SPELL_A = 'spell-a';
const SPELL_B = 'spell-b';
const SPELL_C = 'spell-c';
const AVAILABLE = [SPELL_A, SPELL_B, SPELL_C] as const;

function makeSession(): ProgressionChoiceSession {
  return new ProgressionChoiceSession();
}

describe('ProgressionChoiceSession', () => {
  describe('begin', () => {
    it('starts clean with no selection and no pending state', () => {
      const session = makeSession();
      session.begin(OFFER_1);

      expect(session.selectedSpellId).toBe('');
      expect(session.isPending).toBe(false);
      expect(session.pendingOfferId).toBe('');
    });
  });

  describe('confirm', () => {
    it('returns null before any selection and stays not pending', () => {
      const session = makeSession();
      session.begin(OFFER_1);

      expect(session.confirm()).toBeNull();
      expect(session.isPending).toBe(false);
      expect(session.pendingOfferId).toBe('');
    });

    it('returns null when called without begin', () => {
      const session = makeSession();

      expect(session.confirm()).toBeNull();
      expect(session.isPending).toBe(false);
    });
  });

  describe('select', () => {
    it('rejects a selection for a different offer', () => {
      const session = makeSession();
      session.begin(OFFER_1);

      expect(session.select(OFFER_2, SPELL_A, AVAILABLE)).toBe(false);
      expect(session.selectedSpellId).toBe('');
      expect(session.isPending).toBe(false);
    });

    it('rejects an empty spell id', () => {
      const session = makeSession();
      session.begin(OFFER_1);

      expect(session.select(OFFER_1, '', AVAILABLE)).toBe(false);
      expect(session.selectedSpellId).toBe('');
    });

    it('rejects a spell that is not among the available ids', () => {
      const session = makeSession();
      session.begin(OFFER_1);

      expect(session.select(OFFER_1, 'spell-unknown', AVAILABLE)).toBe(false);
      expect(session.selectedSpellId).toBe('');
      expect(session.isPending).toBe(false);
    });

    it('accepts a valid selection and updates selectedSpellId', () => {
      const session = makeSession();
      session.begin(OFFER_1);

      expect(session.select(OFFER_1, SPELL_B, AVAILABLE)).toBe(true);
      expect(session.selectedSpellId).toBe(SPELL_B);
    });

    it('does not set pending state on selection alone', () => {
      const session = makeSession();
      session.begin(OFFER_1);
      session.select(OFFER_1, SPELL_B, AVAILABLE);

      expect(session.selectedSpellId).toBe(SPELL_B);
      expect(session.isPending).toBe(false);
      expect(session.pendingOfferId).toBe('');
    });

    it('allows switching to another offered spell before confirming', () => {
      const session = makeSession();
      session.begin(OFFER_1);

      expect(session.select(OFFER_1, SPELL_A, AVAILABLE)).toBe(true);
      expect(session.select(OFFER_1, SPELL_C, AVAILABLE)).toBe(true);
      expect(session.selectedSpellId).toBe(SPELL_C);
      expect(session.isPending).toBe(false);
    });

    it('accepts a readonly array of available ids', () => {
      const session = makeSession();
      session.begin(OFFER_1);

      expect(session.select(OFFER_1, SPELL_A, AVAILABLE as readonly string[])).toBe(true);
      expect(session.selectedSpellId).toBe(SPELL_A);
    });
  });

  describe('confirm after selection', () => {
    it('returns the exact request and marks pending on first confirm', () => {
      const session = makeSession();
      session.begin(OFFER_1);
      session.select(OFFER_1, SPELL_B, AVAILABLE);

      expect(session.confirm()).toEqual({ offerId: OFFER_1, spellId: SPELL_B });
      expect(session.isPending).toBe(true);
      expect(session.pendingOfferId).toBe(OFFER_1);
    });

    it('returns the last selected spell in the request', () => {
      const session = makeSession();
      session.begin(OFFER_1);
      session.select(OFFER_1, SPELL_A, AVAILABLE);
      session.select(OFFER_1, SPELL_C, AVAILABLE);

      expect(session.confirm()).toEqual({ offerId: OFFER_1, spellId: SPELL_C });
    });

    it('blocks repeated confirm while pending and does not duplicate the request', () => {
      const session = makeSession();
      session.begin(OFFER_1);
      session.select(OFFER_1, SPELL_B, AVAILABLE);
      const first = session.confirm();

      const second = session.confirm();
      expect(second).toBeNull();
      expect(session.isPending).toBe(true);
      expect(session.pendingOfferId).toBe(OFFER_1);
      expect(first).toEqual({ offerId: OFFER_1, spellId: SPELL_B });
    });

    it('blocks select while pending', () => {
      const session = makeSession();
      session.begin(OFFER_1);
      session.select(OFFER_1, SPELL_B, AVAILABLE);
      session.confirm();

      expect(session.select(OFFER_1, SPELL_C, AVAILABLE)).toBe(false);
      expect(session.selectedSpellId).toBe(SPELL_B);
      expect(session.isPending).toBe(true);
    });

    it('blocks select for another offer while pending', () => {
      const session = makeSession();
      session.begin(OFFER_1);
      session.select(OFFER_1, SPELL_B, AVAILABLE);
      session.confirm();

      expect(session.select(OFFER_2, SPELL_A, AVAILABLE)).toBe(false);
      expect(session.selectedSpellId).toBe(SPELL_B);
    });
  });

  describe('clearPending', () => {
    it('retains offer and selected spell and permits confirming the same request again', () => {
      const session = makeSession();
      session.begin(OFFER_1);
      session.select(OFFER_1, SPELL_B, AVAILABLE);
      expect(session.confirm()).toEqual({ offerId: OFFER_1, spellId: SPELL_B });

      session.clearPending();
      expect(session.isPending).toBe(false);
      expect(session.pendingOfferId).toBe('');
      expect(session.selectedSpellId).toBe(SPELL_B);

      expect(session.confirm()).toEqual({ offerId: OFFER_1, spellId: SPELL_B });
      expect(session.isPending).toBe(true);
      expect(session.pendingOfferId).toBe(OFFER_1);
    });

    it('allows selecting a different spell after clearing pending', () => {
      const session = makeSession();
      session.begin(OFFER_1);
      session.select(OFFER_1, SPELL_B, AVAILABLE);
      session.confirm();

      session.clearPending();
      expect(session.select(OFFER_1, SPELL_A, AVAILABLE)).toBe(true);
      expect(session.selectedSpellId).toBe(SPELL_A);
      expect(session.confirm()).toEqual({ offerId: OFFER_1, spellId: SPELL_A });
    });

    it('is safe to call when nothing is pending', () => {
      const session = makeSession();
      session.begin(OFFER_1);

      session.clearPending();
      expect(session.isPending).toBe(false);
      expect(session.selectedSpellId).toBe('');
    });
  });

  describe('begin on a new offer', () => {
    it('starts fresh selection and pending state for the new offer', () => {
      const session = makeSession();
      session.begin(OFFER_1);
      session.select(OFFER_1, SPELL_B, AVAILABLE);
      session.confirm();
      expect(session.isPending).toBe(true);

      session.begin(OFFER_2);
      expect(session.selectedSpellId).toBe('');
      expect(session.isPending).toBe(false);
      expect(session.pendingOfferId).toBe('');
      expect(session.confirm()).toBeNull();

      expect(session.select(OFFER_2, SPELL_A, AVAILABLE)).toBe(true);
      expect(session.confirm()).toEqual({ offerId: OFFER_2, spellId: SPELL_A });
    });

    it('rejects selections for the previous offer after re-begin', () => {
      const session = makeSession();
      session.begin(OFFER_1);
      session.begin(OFFER_2);

      expect(session.select(OFFER_1, SPELL_A, AVAILABLE)).toBe(false);
      expect(session.selectedSpellId).toBe('');
    });
  });

  describe('clear', () => {
    it('resets everything to the initial state', () => {
      const session = makeSession();
      session.begin(OFFER_1);
      session.select(OFFER_1, SPELL_B, AVAILABLE);
      session.confirm();

      session.clear();
      expect(session.selectedSpellId).toBe('');
      expect(session.isPending).toBe(false);
      expect(session.pendingOfferId).toBe('');
      expect(session.confirm()).toBeNull();
    });

    it('restarts cleanly after clear with a new begin', () => {
      const session = makeSession();
      session.begin(OFFER_1);
      session.select(OFFER_1, SPELL_B, AVAILABLE);
      session.confirm();
      session.clear();

      session.begin(OFFER_2);
      expect(session.select(OFFER_2, SPELL_C, AVAILABLE)).toBe(true);
      expect(session.confirm()).toEqual({ offerId: OFFER_2, spellId: SPELL_C });
    });

    it('is safe to call on a fresh session', () => {
      const session = makeSession();

      session.clear();
      expect(session.selectedSpellId).toBe('');
      expect(session.isPending).toBe(false);
    });
  });

  describe('full flow', () => {
    it('covers reconnect retry: confirm, fail, clearPending, confirm again, then next offer', () => {
      const session = makeSession();
      session.begin(OFFER_1);

      expect(session.select(OFFER_1, SPELL_A, AVAILABLE)).toBe(true);
      expect(session.confirm()).toEqual({ offerId: OFFER_1, spellId: SPELL_A });
      expect(session.confirm()).toBeNull();

      session.clearPending();
      expect(session.confirm()).toEqual({ offerId: OFFER_1, spellId: SPELL_A });

      session.begin(OFFER_2);
      expect(session.select(OFFER_2, SPELL_C, AVAILABLE)).toBe(true);
      expect(session.confirm()).toEqual({ offerId: OFFER_2, spellId: SPELL_C });

      session.clear();
      expect(session.isPending).toBe(false);
      expect(session.selectedSpellId).toBe('');
    });
  });
});
