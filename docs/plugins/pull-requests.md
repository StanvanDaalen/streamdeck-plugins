<!-- top: made by catalog.ps1 from catalog.json -->

# Pull Requests

The open pull requests of your GitHub repositories, and who approved them.

**[Install it](../../README.md#install)** · [All plugins](../../README.md#which-plugin-does-what)

| | |
|---|---|
| **What it is for** | You write code with others on GitHub and want to see what waits for a review, without keeping GitHub open. |
| **You do not need it when** | You do not work with pull requests on GitHub. |
| **You need** | GitHub |
| **Works on** | Keys and dials |
| **Your first step** | Put Pull Requests Key on your Stream Deck. The settings show how to make a GitHub token that can only read, and where your repositories go. |

**What it does**

- How many are open, on one key
- A list for each repository on a dial
- Sees approvals and requested changes
- Looks every minute, only while you can see it

**Goes well with**

- [Calendar](calendar.md): your next meeting beside it
- [Setup](setup.md): your editor, browser and folders open with one press

## Everything it can do

<!-- /top -->

The open pull requests of your GitHub repositories, on a key or a Stream Deck + dial.

- **Pull Requests Key**: how many are open. **Click** opens the list on GitHub, **hold** refreshes. As **Icon** or **Count**, with a **Border**, **Plain**, as **Icon** only or on a **Color** of your own.
- **Pull Requests Dial**: a list for each repository, the newest on top. **Turn** to choose one, **click** to open it, **tap** to refresh. Each gesture can be changed.
- **Reviews**: a check is approved, a cross is changes requested and three dots is still waiting. With teams, **T** (test) and **D** (dev) each have their own verdict: one person who asks for changes is enough for a cross.
- **Ticket**: when titles start with something like ABC-123 the dial finds the tickets by itself, also in the branch or the description. Or fill in the letters under **Ticket prefix**. However it was written (*abc 123*, *Abc_123*), you see ABC-123. A repository without any tickets shows the titles.
- **Show**: choose what is on the dial: number, ticket, title, reviews, the owner and name of the repository, and the counter.
- **Look** of a dial: **Classic**, or **Bold** with a large picture and large text on a filled tile, the same on the dials of all these plugins. Bold comes with full color, less color or none, and with or without a rim.

**Setting it up**: paste a fine-grained GitHub token under **GitHub login** in the settings, with read-only access to *Pull requests*, and to *Members* of the organization when you use teams. Then add your repositories, one on each line: `owner/repo | LABEL | dev, test`. Label and teams can be left out. The token is kept in Windows Credential Manager and only sent to GitHub.

GitHub is asked every minute, or as often as you choose, and only while a key or dial is in sight. Without internet the list stays, with a yellow triangle.
