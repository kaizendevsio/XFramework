import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { test } from 'node:test';

test('audio delivery excludes warm-up and still counts gaps inside the measurement window', async () => {
    // BrowserCallTests serves the production module at this alias.
    const real = new URL('../../../Libraries/Bolt/Bolt.Media.Browser/wwwroot/bolt-media.js', import.meta.url);
    const source = await readFile(new URL('./bolt-media.synthetic.js', import.meta.url), 'utf8');
    const module = await import('data:text/javascript,' + encodeURIComponent(source.replaceAll('./bolt-media.real.js', real.href)));
    const audio = module.createAudioPipeline();
    function receive(sequence) {
        const frame = new DataView(new ArrayBuffer(16));
        frame.setUint32(0, 0x44554142, true);
        frame.setUint32(4, sequence, true);
        audio.decodeFrame(frame.buffer, 0, 1);
    }
    receive(1);
    receive(10);
    globalThis.__boltCallMeasure();
    assert.deepEqual(globalThis.__boltCallResult().audio, []);
    receive(11);
    receive(12);
    assert.equal(globalThis.__boltCallResult().audio[0].delivered, 1);
    receive(14);
    assert.equal(globalThis.__boltCallResult().audio[0].delivered, 0.75);
});
