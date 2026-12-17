# Open Clipboard for Windows

[简体中文](README.md) · Windows preview for x64 · [Mac shortcuts and test coverage (Chinese)](Docs/Parity.md)

[Download the 0.88.0 installer](https://github.com/vibecodingworks/open-clipboard/releases/download/windows-0.88.0-preview/Open-Clipboard-0.88.0-Windows-x64.msi) · [ZIP](https://github.com/vibecodingworks/open-clipboard/releases/download/windows-0.88.0-preview/Open-Clipboard-0.88.0-Windows-x64.zip) · [Release notes and SHA-256 checksums](https://github.com/vibecodingworks/open-clipboard/releases/tag/windows-0.88.0-preview)

<p align="center">
  <img src="Docs/history-en.png" width="330" alt="Searchable clipboard history with a pinned note, links, an image and a color">
  <img src="Docs/keys-en.png" width="300" alt="Keyboard shortcuts for searching, previewing and pasting clips">
</p>

## Start here

Install the MSI on Windows 10 version 1809 or later with .NET Framework 4.8. You can also extract the ZIP and run `OpenClipboard.exe` with all the accompanying files. The app and installer are unsigned. To upgrade, save any open edits and quit from the system tray or Settings before running the new MSI.

1. Launch **Open Clipboard** from Start. Copy a sentence or image. The app starts with new copies and leaves the existing clipboard alone.
2. Place the cursor where you want the content. Press **Ctrl+Alt+V** and type a few words from the clip, a file name or a source app.
3. Check the destination in the footer. Press **Enter** or double-click to paste. **Ctrl+C** copies without pasting. By default **Shift+Enter** removes text formatting for one paste.
4. Press **Space** for a [side-by-side preview](Docs/quick-en.png). Press **Esc** to return. **F1** shows your current shortcuts.

When you open history directly from Start or the tray, Enter copies. If the target changes, a security boundary blocks input or the clipboard changes, automatic paste can stop. Check the clipboard before pasting manually.

**Settings → General** lets you hide the system tray icon and choose which buttons to show in the floating panel title bar. The icon turns amber when recording is paused. If your shortcut is unavailable, the icon temporarily reappears. Hiding it moves taskbar placement to the pointer. Right-click Settings to pin the panel, switch windows, pause recording, save the current clipboard or clear it after confirmation. A pinned panel always shows the unpin button.

**Language** follows the Windows display language. Chinese uses Simplified Chinese and other languages use English. Choose **Settings → General → Language** and quit and reopen the app to override it. This only changes the interface. Your clips, titles, group names and saved rule values stay intact.

To explore without adding to local history, quit the app and run `OpenClipboard.exe --demo --lang=en` or `--demo --lang=zh`. Recording starts paused. Samples and settings disappear on exit. Copy and paste still use the Windows clipboard.

## Useful shortcuts

| Action | Default shortcut |
| --- | --- |
| Show the group sidebar or the preview list | Ctrl+B |
| Switch between floating panel and main window | Ctrl+Shift+Space |
| Switch between rich list, compact list and grid | Ctrl+1, Ctrl+2, Ctrl+3 |
| [Find a group](Docs/panel-keys-default-en.png) or add selected clips to groups | Assign a key or use the group arrow, Ctrl+M |
| Pin or unpin a clip | Ctrl+P |
| Select adjacent clips in the list | Shift+↑ or Shift+↓ |
| Scroll without changing the selection | Home, End, Page Up, Page Down |
| Create text, edit text or annotate an image | Ctrl+N, Ctrl+E |
| Open the clip menu or the extended menu | Shift+F10, Ctrl+Shift+F10 |
| Open a supported file or locate it in Explorer | Ctrl+O, Ctrl+Shift+O |
| Open the [database](Docs/database-en.png) or clipboard inspector | Ctrl+D, Ctrl+Shift+I |
| Open [settings](Docs/settings-en.png) | Ctrl+, |

In **Settings → Shortcuts → History panel**, choose a shortcut for **Find group**. New installations leave this key unassigned. Upgrades keep Ctrl+J, a custom key or a cleared shortcut. Resetting panel keys clears the group shortcut.

In the [group picker](Docs/group-picker-en.png), search for **history** to find **All**, or 📌 for **Pinned**. Press Ctrl+F to edit the filter and Page Up or Page Down to move by a page. Clearing the filter returns to the active group when available. Hover for the full name and membership count. The action changes with the selection. Ctrl+Shift+N in the panel creates a regular group using the filter as its suggested name.

Bracket shortcuts in settings, tooltips and F1 follow the current input layout. Hover over the default previous and next group shortcuts to see their alternate keys. Automatic paste verifies Ctrl+V with the [target keyboard layout](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-getkeyboardlayout) after focus returns. If the [mapping](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-mapvirtualkeyexw) is ambiguous, the clip remains available for manual paste.

When a selected clip scrolls out of view, click **Show selection** in the footer. With multiple clips selected, click the [offscreen count](Docs/selection-en.png) to jump to a selected clip outside the current view. The keyboard anchor and paste order stay the same.

## Long text

The clipboard, OLE drops and inspector also recognize [Mac text formats and UTF-8 MIME aliases](App/Core/TextRepresentations.cs), including UTF-16 with a byte order mark, HTML and RTF. Windows Unicode text takes priority. If a plain representation is broken, the app skips text recovery from alternate markup. Alias reads are limited to about 2 MiB each.

Standalone `public.url` HTTP and HTTPS links can carry a `public.url-name` title. A local `public.file-url` or a legacy Finder list becomes text, preserving the order and repetitions. These paths are checked against file exclusions as one group. The app never tries to access a file from the other computer.

Copy, drop or import a plain record up to **6,291,456 UTF-16 code units** (12 MiB). Your clip and history limits still apply. Above 524,288 units only the plain representation is saved. Archives containing these records use v10 and require Windows 0.77.0 or newer.

Search for `cafe42`, press **Space** to [jump to Café４２](Docs/long-capture.png) and use **Ctrl+G** or **Ctrl+Shift+G** to navigate matches. Copy or paste the record to use the full text. Select text manually to copy a fragment.

Press **Ctrl+E** to [edit from the current selection](Docs/long-editor.png). Use **Ctrl+Page Up / Page Down** to browse sections, **Ctrl+Home / End** to reach the ends and **Ctrl+A** to select this section. Leaving a section groups its changes into one undo step. Find, Replace All and Save apply to the whole record. Editing uses exact matches.

## Image groups

Copy or drag a multi-page TIFF as image data to keep its pages together. File paths from Explorer still use file previews. Press **Space** to [browse the group](Docs/grouped-preview.png) with the arrow keys or thumbnails. The top buttons copy or save the current PNG at full resolution. **Ctrl+E** edits only the current image. From the list it opens an [image picker](Docs/grouped-choice.png).

Clipboard bridges and drag sources can also send `public.png`, `public.jpeg`, `public.tiff`, `com.microsoft.bmp`, `com.compuserve.gif` or `com.microsoft.ico`. The bytes must match the named type. A generic `public.image` is accepted only for those recognized bitmap formats. The editor, inspector and image exclusion rules recognize these names too.

You can also copy or drag a selection made entirely of inline PNG or JPEG images. The app reads self-contained HTML data URLs and hex-encoded RTF pictures within the 2 MiB format limit. It preserves order and repeated images, honors image exclusions and never downloads missing files. When the browser supplies only the images’ alt text, it becomes the searchable title. Selections with additional text stay searchable as text.

Open a [mixed selection](Docs/inline-preview.png) to read text and embedded PNG or JPEG pictures together. Select one image and press **Ctrl+C** to copy a full-size PNG. Copy a [range of text and images](Docs/inline-selected.png) to keep emphasis and line breaks. Switching to plain text and back or detaching a preview preserves the selection. With image capture disabled, new mixed clips keep plain text only. PNG and JPEG exclusion rules apply to both HTML and RTF, even if only one is shown.

Press **Ctrl+E** to [edit a mixed clip](Docs/inline-editor.png). Rich text supports pictures, mixed paste, cut, undo, redo and replace all. **Ctrl+Shift+V** inserts just the text. Switching to plain text removes pictures and styles. Press **Ctrl+Z** to restore them. Saving checks that the generated clip still has the same images in the right places. The 2 MiB format limit includes embedded pictures. If saving fails, the draft stays open.

[Dark editors](Docs/inline-editor-dark.png) follow the same color preference as previews. Hover over a color tool to see its source value. Switching themes preserves the selection, undo history and original colors for saving and copying.

Right-click the toolbar or press **Ctrl+Shift+T** to [customize this editor](Docs/editor-toolbar-en.png). Drag a handle or use **Alt+↑ / ↓** to reorder tools. Press **Space** to show or hide a group. On the Save row, press **← / →** to move the button between the title bar and the toolbar. **Ctrl+S** works even when Save is hidden. Choose Done to keep the layout in this window or press Esc to cancel.

Select multiple articles to copy, paste or drag them with inline pictures intact. The order follows the history list, with a line break between clips. In a rich draft, open history with **Ctrl+Alt+V**, choose text, images or both, and press **Enter** to insert them together. **Ctrl+Z** undoes the entire insertion. Use smaller batches if the combined draft would exceed the format limit.

Press **Enter** with a paste target to send each image about a second apart. Typing, switching apps or copying something else interrupts the sequence. **Ctrl+C** copies the whole group as a rich document. **Ctrl+S** [saves numbered files](Docs/grouped-export.png). Dragging out and sharing also include every image.

### Microsoft Word

In a [desktop Word document pane](https://learn.microsoft.com/windows/win32/api/oleacc/nf-oleacc-accessibleobjectfromwindow), multi-select text, mixed text and pictures, file lists or Markdown links for automatic paste in display order, about a second apart. Each clip ends with a paragraph break. Pictures within a group stay together. Image-only batches have no extra breaks. The app checks the original pane, input and clipboard again before each break. Find boxes, dialogs and browsers keep their ordinary paste behavior. **Ctrl+C**, manual paste and full-path conversion still prepare the entire selection at once.

Each group holds up to 64 PNGs, 12 MiB and 96 million pixels in total, subject to your clip limits. Use Windows 0.70.0 or newer to restore groups from a local archive. PasteNow export splits them into individual PNGs.

## Color samples

Open a [transparent color](Docs/color-alpha.png) with Space. The checkerboard shows opacity and the small dot shows the fully opaque hue. Click HEX or RGBA to copy a converted value. Marked 4- and 8-digit codes use [CSS order](https://www.w3.org/TR/css-color/#hex-notation) with alpha last. Normal paste preserves the original text.

When a clip only provides a supported [native color](Docs/inspector-color.png), history stores a normalized HEX string. Apple RGB and grayscale components are treated as approximate sRGB values without loading profiles. PasteNow import counts these as text conversions. Copying or dragging a single marked plain color also offers `application/x-color` to compatible apps. Use plain text mode to send only text.

## Memory and previews

[Low memory reminders](Docs/memory.png) in **Settings → General** are optional and off by default. Open Clipboard automatically releases idle caches and pauses new thumbnails and styled excerpts when Windows reports low memory. Current previews and drafts stay open. When memory is plentiful again, visible cards resume without resetting your search. The local diagnostic report lists memory state changes.

Images and saved file covers share one background decoder and a cache of up to 32 images and 8 MiB of decoded pixels. At most 48 formatted captions are cached. Cards use a plain excerpt for combined formatting over 96 KiB or text over 65,536 UTF-16 units. The original clip is still available for previews, editing and pasting.

## Privacy and migration

- Pause recording from the tray. In **Settings → Privacy**, exclude apps and add rules for new clips. You can test a rule against the clipboard. Exclusions leave existing history intact.
- Recording, drag import and the clipboard inspector honor [Mac privacy and temporary markers](App/Core/PrivacyMarkers.cs), including those from 1Password and KeeWeb. A tagged item in a Mac or PasteNow selection skips the entire clip. The [import review](Docs/mac-marked-en.png) shows how many clips were filtered, separately from unsupported data. It omits the content and source. Existing clips stay in history.
- By default, history lives in `%LOCALAPPDATA%\OpenClipboard\Windows\history.sqlite`. Windows DPAPI protects content, sources, settings, titles and group data under the current user account. IDs, timestamps, sizes and some flags remain visible. Software running as you can potentially read the data.
- If some records cannot be decoded, the rest of your history is available. See **Settings → Data** for the number set aside. These records stay in the database and are retried on startup. Search, routine cleanup and export skip them. Resetting the database permanently deletes them. Large attachments are checked on demand and may still fail to preview or export.
- If the database header is invalid or SQLite reports corruption, launch the app directly to choose whether to create an empty history. Quit is the default. You can locate the file first. Permission, lock and settings errors never trigger this switch.
- A confirmed switch keeps the old files in place. The sibling file `active-history-name` points to a new `history-recovered-<UUID>.sqlite`. Avoid older builds that ignore this file. The new database starts paused. Import a local backup if available, then check exclusions in **Privacy** before resuming. Previous settings and rules don't carry over.
- In **Settings → Data**, review limits and storage. Use a local `.ocwin` archive for a backup on the same Windows profile and computer. Moving to another account or reinstalling Windows may make it unreadable.
- Choose **+ → Import from Mac**, **Ctrl+D → Import** or **Settings → Data management** to open a local `.ocarchive`. [Review counts](Docs/mac-import-en.png) before merging. Press Esc to cancel. Archives from Mac are unencrypted. Keep them private and import only trusted files.
- The [retention estimate](Docs/mac-repeat-en.png) shows how many imported clips will leave All at the next cleanup. Grouped clips stay in their groups. The same preview applies to PasteNow and local backups. Local backups warn separately about expired unpinned clips outside regular groups.
- Mac imports support legacy `public.plain-text` and `NSFilenamesPboardType` data. XML or binary lists up to 256 KiB retain ordered paths as text, including duplicates, without reading the files. Incomplete lists are skipped.
- Mixed selections become a single formatted clip with ordered images, captions and supported styles. A text selection keeps its text when a backup bitmap is also present. Mixed documents must fit the 2 MiB HTML limit. Unsupported combinations are skipped together.
- Missing image captions get a dimension label such as `[2 × 1 px]`. Reimporting a Mac selection in a different UI language can match the full original from 0.86.0 in either language. Explicit captions are preserved.
- Find older and hidden clips in **Imported from Mac**. Import retains dates, display names, titles, pins, groups and manual order. Existing local titles and positions win. Supports Unicode, common HTML and RTF, URLs, colors, PDF and supported images. Mac files become text references. Unsupported items and conditions are skipped as a whole. App names and Windows content types can affect smart matches. Settings, statistics and exclusions stay local.
- Select [multiple content types](Docs/smart-kinds-en.png) in a single condition. Any of the selected types satisfies the condition. Windows backups containing such rules use revision 11 and require Windows 0.81.0 or later.
- **Today** starts at local midnight. **Text**, **Images** and **Links** match both primary and secondary formats. A named link with a text representation can appear under both Links and Text. A file with a snapshot of its first image also appears under Images. The upgrade keeps group order, edits and deletions. Backups with these defaults require Windows 0.58.0 or later (revision 5), or a newer reader for later features.
- Choose a common [type ID](Docs/default-view-en.png) by name or select **Enter a type ID…**. Save the group with Ctrl+S or Ctrl+Enter.
- One Mac archive can contain up to 512 MiB, 10,000 items, 512 groups and 100,000 memberships. Each binary property list is limited to 32 MiB. Local capacity limits still apply.
- In **Settings → Data management → Export for Mac** or **Ctrl+D → Export**, save an `.ocarchive` for the Mac archive importer. A full export includes readable hidden clips, titles, dates, pins, groups, manual order and ordered image sets. System groups and the **Imported from Mac** collection are omitted.
- Both directions keep unmodified default smart groups on the source device. The destination uses its own views, avoiding duplicate names even across languages. Custom, edited and renamed groups transfer where the rules are supported. The [export preview](Docs/mac-export-en.png) counts the views that stay on this device.
- Right-click a regular group or the pinned list to [export that group](Docs/mac-export-group-en.png). It includes every member regardless of the selection and search, without other memberships.
- **Mac archives are unencrypted.** [Review the scope and counts](Docs/mac-export-en.png) before writing. File clips include paths as text, without files or image snapshots. Settings, exclusions and usage counts stay local. Unsupported smart groups are skipped as a whole. Windows apps have transfer identifiers. Source and file conditions may match differently on Mac. See the [Swift round-trip checks](Tests/Compatibility/README.md). Keep a local `.ocwin` backup for Windows recovery.
- Use **Ctrl+D** to import or export PasteNow JSON for transfer between Windows and macOS. **JSON is plain text** and can contain text, images, paths, app names and selected rules. Keep it private. Check the preview for skipped data.
- Web previews and title lookups can contact the sites in your history. Automatic loading and title lookup start off. The help pages and Windows release history work offline.

The [Chinese guide](README.md) includes the format limits, build steps and test procedures.
