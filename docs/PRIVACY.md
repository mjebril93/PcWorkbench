# Privacy policy

PcWorkbench has no account, no ads and no usage tracking, and its maker receives no data from it. Its settings, history and reports stay on your PC, in `%LOCALAPPDATA%\PcWorkbench`.

It goes online only for the things below. Whichever service is contacted sees your internet (IP) address, as with any website.

## By itself

| What | Contacts | Turn it off |
|---|---|---|
| Looks for a newer PcWorkbench once a day. Nothing about your PC is sent | GitHub | Settings → Updates |

## When you use a feature

| Feature | Contacts | What is sent |
|---|---|---|
| Updating PcWorkbench | GitHub | Only the download request |
| Web search in the command bar (starting with `?` or `search`) | DuckDuckGo, Wikipedia | What you typed, looked up as you type |
| "Search the web" results you open | Google or DuckDuckGo, in your browser | What you typed |
| Asking for your public address (`my ip`) | api.ipify.org, or icanhazip.com if that fails | Only the request |
| Setting up Ask your PC | Hugging Face, NuGet | Only the download requests. The AI then runs on your PC and your questions aren't sent |
| Connections page, and questions about your connections | Your usual DNS server | The addresses your PC is connected to, to find their names |
| Network page tests | Your router and the servers named on the page | A ping |
| App updates, and the Dashboard's health check | winget (Microsoft) and the apps' own download servers | What winget sends |
| Driver updates, the health check, Windows repair | Windows Update (Microsoft) | What Windows Update sends |
| Reading a crash dump with WinDbg | Microsoft's symbol server | Which Windows files need symbols; not the dump itself |
| Bringing back a removed app | Microsoft Store | What the Store sends |

The phone remote is off until you turn it on. Your phone then talks directly to your PC over your home network.

These services have their own privacy policies: [GitHub](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement), [DuckDuckGo](https://duckduckgo.com/privacy), [Wikipedia](https://foundation.wikimedia.org/wiki/Policy:Privacy_policy), [Google](https://policies.google.com/privacy), [Hugging Face](https://huggingface.co/privacy), [Microsoft](https://privacy.microsoft.com/privacystatement).
