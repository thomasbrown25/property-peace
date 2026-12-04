import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';

async function listingApiWith(axios) {
  const source = (await readFile(new URL('./listing.js', import.meta.url), 'utf8'))
    .replace(/^import .*;\r?\n/gm, '')
    .replace('export default listingApi;', '');
  return new Function('axiosServices', 'FormData', `${source}\nreturn listingApi;`)(axios, class TestFormData {
    entries = [];
    append(key, value) { this.entries.push([key, value]); }
  });
}

test('concurrent listing creates issue one post, including a null image collection', async () => {
  let resolve;
  const calls = [];
  const api = await listingApiWith({
    post: (_url, body) => {
      calls.push(body);
      return new Promise((done) => { resolve = done; });
    }
  });

  const listing = { propertyId: 42, unitId: null };
  const first = api.createListing(listing, null);
  const second = api.createListing({ unitId: null, propertyId: 42 }, null);
  assert.strictEqual(first, second);
  assert.equal(calls.length, 1);
  resolve({ data: { success: true, data: { id: 11 } } });
  assert.deepEqual(await first, { success: true, data: { id: 11 } });
});

test('distinct listing inputs and distinct file objects do not share a create request', async () => {
  const calls = [];
  const api = await listingApiWith({
    post: async (_url, body) => {
      calls.push(body);
      return { data: { success: true } };
    }
  });

  await Promise.all([
    api.createListing({ propertyId: 42 }, []),
    api.createListing({ propertyId: 43 }, [])
  ]);

  const photoOne = { name: 'front.jpg', size: 12, type: 'image/jpeg', lastModified: 1 };
  const photoTwo = { ...photoOne };
  await Promise.all([
    api.createListing({ propertyId: 42 }, [photoOne]),
    api.createListing({ propertyId: 42 }, [photoTwo])
  ]);

  assert.equal(calls.length, 4);
});

test('a failed listing create is released for a later retry', async () => {
  let attempts = 0;
  const api = await listingApiWith({
    post: async () => {
      attempts += 1;
      if (attempts === 1) throw new Error('network unavailable');
      return { data: { success: true } };
    }
  });

  await assert.rejects(api.createListing({ propertyId: 42 }, []), /network unavailable/);
  await Promise.resolve();
  await api.createListing({ propertyId: 42 }, []);
  assert.equal(attempts, 2);
});
