import { describe, expect, it } from 'vitest';
import { ChessPieceDto } from './types';
import { computeGeometricTargets } from './chessView';

function piece(id: string, type: ChessPieceDto['type'], color: ChessPieceDto['color'], square: string): ChessPieceDto {
  return { id, type, color, square };
}

describe('Wizard Chess geometric move hints', () => {
  it('computes pawn single, double and diagonal capture moves and respects blockers', () => {
    const pieces = [
      piece('wp', 'pawn', 'white', 'e2'),
      piece('bp', 'pawn', 'black', 'd3'),
      piece('bp2', 'pawn', 'black', 'e3'),
    ];
    const targets = computeGeometricTargets(pieces[0], pieces);
    expect(targets.has('e2')).toBe(false);
    expect(targets.has('e3')).toBe(false);
    expect(targets.has('e4')).toBe(false);
    expect(targets.has('d3')).toBe(true);
    expect(targets.has('f3')).toBe(false);
  });

  it('allows knight jumps and blocks rook sliding with friendly pieces and kings', () => {
    const knight = piece('wn', 'knight', 'white', 'd4');
    const knightTargets = computeGeometricTargets(knight, [knight, piece('wp', 'pawn', 'white', 'e2')]);
    expect(knightTargets.size).toBe(7);
    expect(knightTargets.has('e2')).toBe(false);
    expect(knightTargets.has('f5')).toBe(true);

    const rook = piece('wr', 'rook', 'white', 'a1');
    const blockers = [
      rook,
      piece('wp', 'pawn', 'white', 'a3'),
      piece('bp', 'pawn', 'black', 'c1'),
      piece('bk', 'king', 'black', 'a8'),
    ];
    const rookTargets = computeGeometricTargets(rook, blockers);
    expect(rookTargets.has('a2')).toBe(true);
    expect(rookTargets.has('a3')).toBe(false);
    expect(rookTargets.has('a4')).toBe(false);
    expect(rookTargets.has('b1')).toBe(true);
    expect(rookTargets.has('c1')).toBe(true);
    expect(rookTargets.has('d1')).toBe(false);
    expect(rookTargets.has('a8')).toBe(false);
  });
});
