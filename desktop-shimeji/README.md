# Shimeji characters

Small characters for the Windows 11 desktop. They walk, climb, sit on your windows, can be picked up and thrown, and talk through an AI provider you choose.

![Tick, the character that comes with it](docs/preview.png)

Tick is drawn by the program. Other characters come from the usual Shimeji packs, loaded from the [widget manager](../widget-manager) or the right-click menu:

![The window for loading characters and linking them to an AI](docs/characters.png)

## Install

Press Install in the [widget manager](../widget-manager), or double-click `install.cmd` in this folder. [README.txt](README.txt) covers daily use, packs, AI links, costs and removal.

## How it works

Everything is in `DesktopShimeji.cs` (C# 5, WPF).

- **Packs:** `img/<Name>/shime1.png` and up, with an optional `actions.xml`, the [layout described by shimejis.xyz](https://shimejis.xyz/faq). Only pictures and `actions.xml` are copied, and its scripts are never run.
- **AI:** plain HTTPS requests to [Claude](https://platform.claude.com/docs/en/api/messages), [OpenAI](https://developers.openai.com/api/docs/guides/migrate-to-responses), [Gemini](https://ai.google.dev/api/generate-content) or a local [Ollama](https://docs.ollama.com/api/chat), with the user's own key from [Windows Credential Manager](https://learn.microsoft.com/windows/win32/api/wincred/nf-wincred-credwritew).
- **Naughty mode** (off at first): takes the mouse for three seconds at most. Esc, a click or a tug ends it.

## Credits

The timing of the standard movements follows the default configuration of [Shimeji-ee](https://github.com/gil/shimeji-ee) (Shimeji-ee Group, New BSD licence), after the original Shimeji by Group Finity. No code or artwork of either is included. The drawings in packs belong to their artists.
