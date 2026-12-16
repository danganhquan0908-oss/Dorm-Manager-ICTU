import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const mobileRoot = path.resolve(__dirname, '..');
const androidResDir = path.join(mobileRoot, 'android', 'app', 'src', 'main', 'res');
const manifestPath = path.join(mobileRoot, 'android', 'app', 'src', 'main', 'AndroidManifest.xml');

if (!fs.existsSync(manifestPath)) {
  console.log('[DormFix Mobile] Android project not generated yet; skipping configure-android.');
  process.exit(0);
}

// 1. Patch AndroidManifest.xml with camera/gallery/notifications permissions + dormfix://auth deep link
let manifest = fs.readFileSync(manifestPath, 'utf8');
const requiredPermissions = [
  'android.permission.ACCESS_NETWORK_STATE',
  'android.permission.CAMERA',
  'android.permission.READ_MEDIA_IMAGES',
  'android.permission.POST_NOTIFICATIONS'
];

for (const perm of requiredPermissions) {
  if (!manifest.includes(perm)) {
    manifest = manifest.replace(
      '<uses-permission android:name="android.permission.INTERNET" />',
      `<uses-permission android:name="android.permission.INTERNET" />\n    <uses-permission android:name="${perm}" />`
    );
  }
}

if (!manifest.includes('android:scheme="dormfix"')) {
  const deepLinkIntent = `
            <intent-filter>
                <action android:name="android.intent.action.VIEW" />
                <category android:name="android.intent.category.DEFAULT" />
                <category android:name="android.intent.category.BROWSABLE" />
                <data android:scheme="dormfix" android:host="auth" />
            </intent-filter>`;
  manifest = manifest.replace(
    '</activity>',
    `${deepLinkIntent}\n        </activity>`
  );
}

fs.writeFileSync(manifestPath, manifest, 'utf8');

// 2. Patch Android brand colors (Dorm Manager Sovereign Navy #162C63)
const valuesDir = path.join(androidResDir, 'values');
fs.mkdirSync(valuesDir, { recursive: true });
const colorsPath = path.join(valuesDir, 'colors.xml');
const colorsXml = `<?xml version="1.0" encoding="utf-8"?>
<resources>
    <color name="colorPrimary">#162C63</color>
    <color name="colorPrimaryDark">#0F1E46</color>
    <color name="colorAccent">#2A5BD7</color>
    <color name="ic_launcher_background">#162C63</color>
</resources>
`;
fs.writeFileSync(colorsPath, colorsXml, 'utf8');

// 3. Copy DormFix KTX icons into Android mipmap densities
const icon512 = path.join(mobileRoot, 'www', 'icons', 'icon-512.png');
const icon192 = path.join(mobileRoot, 'www', 'icons', 'icon-192.png');
const iconMaskable = path.join(mobileRoot, 'www', 'icons', 'icon-maskable-512.png');

if (fs.existsSync(icon512) && fs.existsSync(icon192)) {
  const mipmaps = ['mipmap-mdpi', 'mipmap-hdpi', 'mipmap-xhdpi', 'mipmap-xxhdpi', 'mipmap-xxxhdpi'];
  for (const dirName of mipmaps) {
    const dir = path.join(androidResDir, dirName);
    if (!fs.existsSync(dir)) continue;
    const src = (dirName === 'mipmap-mdpi' || dirName === 'mipmap-hdpi') ? icon192 : icon512;
    fs.copyFileSync(src, path.join(dir, 'ic_launcher.png'));
    fs.copyFileSync(src, path.join(dir, 'ic_launcher_round.png'));
    if (fs.existsSync(iconMaskable)) {
      fs.copyFileSync(iconMaskable, path.join(dir, 'ic_launcher_foreground.png'));
    }
  }
}

console.log('[DormFix Mobile] Configured AndroidManifest.xml permissions, dormfix://auth deep link, colors, and icons.');
