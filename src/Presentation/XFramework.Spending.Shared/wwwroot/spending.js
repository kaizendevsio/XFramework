// Spending UI preferences. The UI itself runs no JavaScript (Framework7 is used for its CSS only);
// this module only remembers the chosen theme, appearance and motion level on this device, saves CSV exports, prepares receipt photos, tells an Apple
// device apart in a browser, and reports the device's dark-mode and reduce-motion settings as they change.
const keys = {
    theme: 'xframework.spending.theme',
    appearance: 'xframework.spending.appearance',
    motion: 'xframework.spending.motion'
};
const darkQuery = '(prefers-color-scheme: dark)';
const reducedMotionQuery = '(prefers-reduced-motion: reduce)';

function read(key) {
    try { return localStorage.getItem(key); } catch { return null; } // storage blocked: use the default
}

function write(key, value) {
    try { localStorage.setItem(key, value); } catch { /* not persisted; the choice still applies now */ }
}

function matches(query) {
    return !!(window.matchMedia && window.matchMedia(query).matches);
}

export function readPreferences() {
    const ua = navigator.userAgent || '';
    return {
        theme: read(keys.theme),
        appearance: read(keys.appearance),
        motion: read(keys.motion),
        apple: /iPhone|iPad|iPod|Macintosh|Mac OS X/.test(ua),
        dark: matches(darkQuery),
        reducedMotion: matches(reducedMotionQuery)
    };
}

export function save(name, value) {
    if (keys[name]) write(keys[name], value);
}

/**
 * Reports device setting changes: dotnetRef.OnSystemDarkChanged(bool) and dotnetRef.OnSystemReducedMotionChanged(bool).
 * Returns an object whose dispose() stops listening.
 */
export function watchSystem(dotnetRef) {
    if (!window.matchMedia) return null;
    const dark = window.matchMedia(darkQuery);
    const motion = window.matchMedia(reducedMotionQuery);
    const onDark = e => dotnetRef.invokeMethodAsync('OnSystemDarkChanged', e.matches);
    const onMotion = e => dotnetRef.invokeMethodAsync('OnSystemReducedMotionChanged', e.matches);
    dark.addEventListener('change', onDark);
    motion.addEventListener('change', onMotion);
    return {
        dispose: () => {
            dark.removeEventListener('change', onDark);
            motion.removeEventListener('change', onMotion);
        }
    };
}

/**
 * Saves text as a file (CSV export). A UTF-8 byte-order mark lets spreadsheet apps read accents and symbols.
 * Returns false when the platform can't start a download (some embedded web views).
 */
export function downloadText(fileName, text, mime) {
    try {
        const blob = new Blob(['﻿' + text], { type: mime || 'text/csv;charset=utf-8' });
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = fileName;
        link.rel = 'noopener';
        document.body.appendChild(link);
        link.click();
        link.remove();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
        return true;
    } catch {
        return false;
    }
}

// ── Receipt photos ───────────────────────────────────────────────────────────────────────────
// A chosen photo is redrawn on a canvas: that applies the camera's EXIF orientation (portrait receipts stay upright)
// and drops all metadata, including GPS location, before anything leaves the device. It is also scaled down to at
// most `maxDimension` pixels. Formats the browser can't decode (e.g. HEIC outside Safari) are sent as is only if they
// are already JPEG, PNG or WebP; the server validates every file's structure either way.
const pickedPhotos = new Map();
let photoSequence = 0;
const photoTypes = ['image/jpeg', 'image/png', 'image/webp'];
const photoLimit = 10 * 1024 * 1024;

export async function readPhoto(input, maxDimension, quality) {
    const file = input && input.files && input.files[0];
    if (!file) return null;
    try {
        if (file.size > 40 * 1024 * 1024) return { error: 'This photo is too large. Choose one under 40 MB.' };
        let blob = null;
        let width = 0;
        let height = 0;
        try {
            const bitmap = await createImageBitmap(file, { imageOrientation: 'from-image' });
            const scale = Math.min(1, maxDimension / Math.max(bitmap.width, bitmap.height));
            width = Math.max(1, Math.round(bitmap.width * scale));
            height = Math.max(1, Math.round(bitmap.height * scale));
            const canvas = document.createElement('canvas');
            canvas.width = width;
            canvas.height = height;
            const context = canvas.getContext('2d');
            context.fillStyle = '#fff'; // transparent PNGs become white, as on paper
            context.fillRect(0, 0, width, height);
            context.drawImage(bitmap, 0, 0, width, height);
            if (bitmap.close) bitmap.close();
            blob = await new Promise(resolve => canvas.toBlob(resolve, 'image/jpeg', quality));
        } catch {
            blob = null;
        }
        if (!blob) {
            if (!photoTypes.includes(file.type)) return { error: "This photo can't be read here. Choose a JPEG, PNG or WebP photo." };
            blob = file; // sent unchanged; the server still checks it
        }
        if (blob.size > photoLimit) return { error: 'Photos can be up to 10 MB.' };
        const token = 'photo-' + (++photoSequence);
        const preview = URL.createObjectURL(blob);
        pickedPhotos.set(token, { blob, preview });
        return { token, type: blob.type || file.type, size: blob.size, width, height, preview };
    } finally {
        input.value = ''; // picking the same file again still fires a change
    }
}

/** The picked photo's bytes (marshalled to .NET as byte[]). */
export async function takePhotoBytes(token) {
    const photo = pickedPhotos.get(token);
    return photo ? new Uint8Array(await photo.blob.arrayBuffer()) : null;
}

export function releasePhoto(token) {
    const photo = pickedPhotos.get(token);
    if (!photo) return;
    URL.revokeObjectURL(photo.preview);
    pickedPhotos.delete(token);
}

// Notes grow with their text: CSS `field-sizing: content` where supported, this fallback elsewhere (Safari, Firefox).
if (typeof CSS !== 'undefined' && !CSS.supports('field-sizing', 'content')) {
    document.addEventListener('input', (e) => {
        const t = e.target;
        if (!(t instanceof HTMLTextAreaElement) || !t.classList.contains('sp-autosize')) return;
        t.style.height = 'auto';
        t.style.height = `${Math.min(Math.max(t.scrollHeight, 88), 176)}px`;
    });
}
