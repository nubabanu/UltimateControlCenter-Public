import test from 'node:test';
import assert from 'node:assert/strict';
import { savedOnlyFilms } from '../src/utils/filmShelf.js';

const saved = { domain: 'film', id: 'tt4444444', title: 'ABCD', year: 2014 };
const file = { id: 'on-disk', title: 'A B C D', year: '2014' };

test('only the saved placeholder is hidden, including when there are two local cuts', () => {
  const local = [file, { ...file, id: 'other-cut' }];
  assert.deepEqual(savedOnlyFilms(local, [saved]), []);
  assert.equal(local.length, 2);
  assert.deepEqual(savedOnlyFilms([], [saved, { domain: 'tv' }]), [saved]);
  assert.deepEqual(savedOnlyFilms([{ ...file, imdbId: saved.id, title: 'Alternate' }], [saved]), []);
});

test('same-name remakes, conflicting IDs and uncertain matches stay separate', () => {
  for (const local of [{ ...file, year: 1998 }, { ...file, year: '' }, { ...file, imdbId: 'tt7777777' }])
    assert.deepEqual(savedOnlyFilms([local], [saved]), [saved]);
  const pair = [saved, { ...saved, id: 'tt7777777' }];
  assert.deepEqual(savedOnlyFilms([file], pair), pair);
  const twoWords = { ...saved, title: 'Now Here' };
  assert.deepEqual(savedOnlyFilms([{ ...file, title: 'Nowhere' }], [twoWords]), [twoWords]);
});
