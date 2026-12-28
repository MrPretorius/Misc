# Shimeji characters

Small characters for the Windows 11 desktop. They walk, climb, sit on your windows, can be picked up and thrown, and talk through an AI provider you choose.

![Tick, the character that comes with it](docs/preview.png)

They also play small scenes and react to what happens on the PC:

![Tick fishing, building, camping and sailing, and reacting to a notification, a frozen program and a low battery](docs/stories.png)

Tick is drawn by the program. Other characters come from the usual Shimeji packs, loaded from the [widget manager](../widget-manager) or the right-click menu:

![The window for loading characters and linking them to an AI](docs/characters.png)

## Install

Press Install in the [widget manager](../widget-manager), or double-click `install.cmd` in this folder. [README.txt](README.txt) covers daily use, packs, AI links, costs and removal.

## How it works

Everything is in `DesktopShimeji.cs` (C# 5, WPF).

- **Packs:** `img/<Name>/shime1.png` and up, with an optional `actions.xml`, the [layout described by shimejis.xyz](https://shimejis.xyz/faq). Only pictures and `actions.xml` are copied, and its scripts are never run.
- **AI:** plain HTTPS requests to [Claude](https://platform.claude.com/docs/en/api/messages), [OpenAI](https://developers.openai.com/api/docs/guides/migrate-to-responses), [Gemini](https://ai.google.dev/api/generate-content) or a local [Ollama](https://docs.ollama.com/api/chat), with the user's own key from [Windows Credential Manager](https://learn.microsoft.com/windows/win32/api/wincred/nf-wincred-credwritew).
- **Stories:** small scenes with props, such as fishing, a sandcastle or a raft that grows a little each time. The idea comes from the screen saver [Johnny Castaway](https://en.wikipedia.org/wiki/Johnny_Castaway). The scenes, words and drawings are new.
- **Reactions:** it looks at the PC every three seconds: battery, power, removable drives, internet, processor, memory, sound level, recycle bin, new files in Downloads, how long nobody touched the PC, notifications, and programs that [do not respond](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-ishungappwindow). It sees that something happened, not what a notification says, what a file is called or which program is stuck. The lines are built in, and none of this goes to the AI.
- **Naughty mode** (off at first): takes the mouse for three seconds at most. Esc, a click or a tug ends it.

## Credits

The timing of the standard movements follows the default configuration of [Shimeji-ee](https://github.com/gil/shimeji-ee) (Shimeji-ee Group, New BSD licence), after the original Shimeji by Group Finity. No code or artwork of either is included. The drawings in packs belong to their artists.
