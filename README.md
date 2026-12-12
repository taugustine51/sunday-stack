# Sunday Stack

Sunday Stack is a personal Windows app for reviewing data structures and algorithms alongside a LeetCode course.

## Run on Windows

Extract `SundayStack-Windows.zip` and open `SundayStack.exe`. The app is portable and uses the Windows .NET Framework 4.8 or later.

## Study with it

1. Open **Sunday reset**. Import the notes you took in the previous week and the LeetCode problems your course assigned. Choose **Open study week** to start. **Try an example week** lets you see a sample session before adding your own material.
2. Open **Today** for a recap and a practice problem. Spend five minutes recalling what you learned, 20 minutes solving, and five minutes reflecting. Reveal related excerpts from your own notes if you need a hint.
3. Log the attempt as **Solved independently**, **Solved with a hint**, or **Still stuck**. Use **Progress** to see which topics to revisit. Sunday Stack can bring back problems you struggled with after a few days.
4. The next Sunday, add your latest material and open a new week. Earlier weeks stay available in **Notes** and **Problems**.

Notes can be `.txt`, `.md`, or `.docx` files. You can also paste text into a new note. For problem lists, paste LeetCode links one per line or import a text, Markdown, CSV, or TSV file. A CSV or TSV can include `title`, `url`, `topic`, and `difficulty` columns. Topic labels help the app match a problem to your notes.

## Run Python and C++ solutions

1. On the **Today** page, open **Code & test** on the practice problem. Choose **Python** or **C++** and enter a console program that reads from standard input and prints its answer. For a LeetCode-style `Solution` class, add the call at the bottom of the Python file or inside `main()` in C++.
2. Add a case and enter its input. Select **Compare output** to compare the printed output with your expected answer, including an empty answer. **Run** executes the selected case and shows output, errors, and a result.
3. **Submit** checks all your saved cases locally. Each case needs an expected answer. Your Python and C++ drafts and shared inputs are saved on this PC for each problem.

The editor uses Python 3 and a C++17-capable `g++` available on Windows or the default WSL distribution. In Ubuntu, install missing tools with `sudo apt install python3 g++`. [Microsoft’s WSL setup guide](https://learn.microsoft.com/en-us/windows/wsl/install)

## Work with your ChatGPT Dot

1. In the ChatGPT desktop app, open your Dot’s profile, go to **Computers**, and allow access to this Windows PC. Keep ChatGPT open while Dot uses the PC. [OpenAI’s connection guide](https://learn.chatgpt.com/docs/dots/computers-and-apps#connect-your-computers)
2. In Sunday Stack, open **Coach** and select **Export brief**. This saves a Markdown brief with your notes, problems, and recent attempts and copies a request with the file path. Paste the request into your Dot chat. Use **Open Dot folder** to find the brief if you want to attach it directly.
3. The brief asks Dot to save a seven-day plan in Sunday Stack’s local Dot folder. Reopen **Today** for the current day’s section or **Coach** for the full plan. You can also use **Copy brief** and bring back the response with **Import Dot’s study plan**.

## Use the same study memory on two Windows PCs

1. Install Sunday Stack 1.1 or later on both PCs and sign in to OneDrive with the same account. On the PC that has your study history, open **Sync → Use OneDrive**. This saves a copy of your study memory in the **Sunday Stack** folder in OneDrive.
2. Once OneDrive finishes uploading that folder, open **Sync → Use OneDrive** on your other PC and choose **Sync now**. You can use **Choose a folder** instead to select the same private folder from another sync provider on each PC.
3. After studying, **Sync now** checks the shared folder for updates. For better offline availability, find the **Sunday Stack** folder in File Explorer, right-click it, and choose **Always keep on this device** on each PC. [OneDrive Files On-Demand guide](https://support.microsoft.com/en-us/onedrive/save-disk-space-with-onedrive-files-on-demand-for-windows)

Sync brings over your Sunday drafts, notes, problem lists, attempts, and Dot study plans. Sunday Stack keeps a local copy in `%LOCALAPPDATA%\SundayStack` so you can keep studying offline. Changes carry over when the shared folder becomes available again and the sync provider delivers them. For edits to the same item, the app keeps one version. **Disconnect** turns off syncing on that PC and keeps your local study memory.

Study recaps and weak-spot tracking run locally. You choose what to send to Dot through Coach.

## Build in VS Code

Open this folder in VS Code and press **Ctrl+Shift+B**. Use **Tasks: Run Task → Run Sunday Stack** to build and launch it. You can also build from PowerShell.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

The build writes `SundayStack.exe` and `SundayStack-Windows.zip` to `dist`.

In a **WSL: Ubuntu** VS Code window, the same tasks use Windows PowerShell through WSL interop. From an Ubuntu terminal, use `bash build-wsl.sh` to build or `bash build-wsl.sh --run` to build and launch. The app still runs on Windows.

### Build for the Microsoft Store

Run `build-store.ps1` in Windows PowerShell with the three values shown on the app’s **Product identity** page in Partner Center. Pass `-MakeAppxPath` if MakeAppx from the Windows SDK is available outside PATH.

```powershell
powershell.exe -NoProfile -File .\build-store.ps1 -PackageName '<Package/Identity/Name>' -Publisher '<Package/Identity/Publisher>' -PublisherDisplayName '<Package/Properties/PublisherDisplayName>'
```

The Store submission package is written to `dist\store`. Microsoft signs it after certification. The Store edition copies the existing portable app’s study data, sync settings, coding drafts, and saved Dot files into its own profile on first launch. [Microsoft Store submission instructions](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/create-app-submission)
