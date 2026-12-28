SHIMEJI CHARACTERS (Windows 11)

Small characters that walk along the taskbar, climb the edges of the screen,
sit on your windows, and talk through an AI provider of your choice.

SETUP
With the widget manager: press Install, then Characters.
Without it: extract this folder and double-click install.cmd. It builds
DesktopShimeji.exe with the compiler that ships with Windows. No administrator
rights are needed.

USE
Click:        talk.
Drag:         pick it up. Let go while moving to throw it.
Right-click:  characters and AI, do something, size, walk on windows, naughty mode, close.
They hide while a program fills the whole screen.

LOADING A SHIMEJI
Open Characters (in the widget manager, or in the right-click menu) and press
Load a Shimeji. It takes the usual packs: a .zip, .rar, .7z or folder with
pictures named shime1.png, shime2.png and so on, one folder for each character.
Only pictures and actions.xml are copied, never programs. From actions.xml the
pictures, speeds and times of the standard movements are used. Movements that a
pack invents itself, its behaviors.xml and its scripts are not.
shimejis.xyz shows characters for its own browser extension and has no
download button. Many of its pages link to the artist, who often has the pack.
The drawings belong to their artists: do not share them without permission.

LINK TO AN AI
Choose a provider for each character. The last choice is used for characters
that you load later.
Claude, ChatGPT models, Gemini:  need an API key from that provider, which
  bills each message to you. A subscription to the chat website is separate.
Ollama:  runs on this PC, without a key or cost.
Keys are kept in Windows Credential Manager, never in a file.
What is sent: the character's name, what you wrote about it, and the last 20
lines of the talk, only to the provider you chose. The talk is not saved here.

STORIES
Every 4 to 10 minutes one of them plays a small scene, such as fishing, a
sandcastle or a message in a bottle. The raft grows a little each time, until it
sails. Right-click, Do something, to pick one. Some days of the year have their
own scene. Characters from packs play them with their standard pictures.

REACTIONS TO THE PC
They react to: a notification, a program that stopped responding, a low battery,
the charger, a USB drive, the internet going or coming back, a busy processor,
full memory, music, a new file in Downloads, an emptied recycle bin, the full
hour, and you coming back. They sleep while you are away.
They do not read the notification or the file's name, and they never close or
change a program. These lines are built in, stay on this PC and are never sent
to the AI. Both can be switched off under Characters.

BY THEMSELVES
Now and then they say or do something. These lines are built in and free.
"Let the linked AI make some of these remarks" is off at first. It costs money,
so it has a limit for each day (10 at first).

NAUGHTY MODE
Off at first. Every 2 to 8 minutes one of them runs off with the mouse, for
three seconds at most. Esc, a click or a firm tug gets it back at once.

SOURCES
Pack layout:  https://shimejis.xyz/faq
Movements:    https://github.com/gil/shimeji-ee/blob/master/conf/actions.xml
Claude:       https://platform.claude.com/docs/en/api/messages
OpenAI:       https://developers.openai.com/api/docs/guides/migrate-to-responses
Gemini:       https://ai.google.dev/api/generate-content
Ollama:       https://docs.ollama.com/api/chat

REMOVE
Run uninstall.cmd. It also deletes the loaded characters and the saved keys.
Remove in the widget manager keeps both.
