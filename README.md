# Vector Mod Distribution

Windows installer and updater for Vector mods.

[VirusTotal report for VectorModSetup.exe (v1.0.0)](https://www.virustotal.com/gui/file/298896c19d48df7266e6b4ef9b241626c301830d0f6288425e8e2740cccc1992)

- [Vector Platform](https://github.com/blackfigure0/vector-mod-platform)
- [Vector Multiplayer](https://github.com/blackfigure0/vector-mod-multiplayer)
- [Vector Appearance](https://github.com/blackfigure0/vector-mod-appearance)
- [Vector Controls](https://github.com/blackfigure0/vector-mod-controls)
- [Vector Tweaks](https://github.com/blackfigure0/vector-mod-tweaks)

Supports signed updates and automatic rollback.

Requires the original Steam version of Vector.

## Builds

Every push to this repository's `main` builds an isolated preview of `VectorModSetup.exe`.
Previews use a loopback master and have no update feed. They are for installation tests only.

For a release candidate, set the Actions variable `VECTOR_MASTER_URL` to the public
HTTPS origin and the Actions secret `VECTOR_UPDATE_KEY` to a persistent RSA private key
in PEM format (3072 or 4096 bits, exponent 65537). Keep a secure backup of that key.
Run [Build Vector Mod](https://github.com/blackfigure0/vector-mod-distribution/actions/workflows/build.yml)
on `main`, enter the version and enable signed updates. The signature covers update metadata
and the payload digest. It does not sign the Windows executable.

The workflow builds all five components from their public `main` branches, records the
exact revisions in `release.json` and uploads an Actions artifact. Test the installer with
a supported Steam copy before publishing. Attach all files inside the candidate artifact
to a release tagged `v<version>`, including the six source archives and checksums.

[Discord](https://discord.gg/5YR2dDsfBg) · [License](LICENSE)