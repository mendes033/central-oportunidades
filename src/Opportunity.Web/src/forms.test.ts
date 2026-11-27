import { describe, it, expect } from 'vitest';
import { makeProfile } from './forms';
describe('perfil', () => {
  it('preserva descrição, frequência e orçamento ao criar um perfil', () => {
    const p = makeProfile('Monitor', '144 Hz', 'monitor', 2000, 60);
    expect(p.name).toBe('Monitor');
    expect(p.description).toBe('144 Hz');
    expect(p.params.keywords).toEqual(['monitor']);
    expect(p.budgetTotal).toBe(2000);
    expect(p.frequencyMinutes).toBe(60);
  });
});
