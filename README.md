# Tunebook for Unity

View JSON game data as tables inside the Unity editor. This is the Unity version of [Tunebook](https://tunebook.pages.dev), and it reads files the same way the website does.

The window is laid out like the Project window: the sections of your file are listed on the left, and the selected section is a table on the right.

## Install

Unity 6 or newer. In **Window › Package Manager**, click **+ › Install package from git URL** and enter:

```
https://github.com/JoshOClock/tunebook-unityw.git
```

This also installs Unity's Newtonsoft JSON package if your project doesn't have it.

## Use

- **Window › Tunebook** opens the window.
- Pick a `.json` file in the toolbar, drag one onto the window, or right-click a `.json` asset and choose **Open in Tunebook**.
- Each top-level list in the file is a section. Click one on the left to see it as a table.
- Lists inside rows fold open as folders, like a world's levels.
- Click a column header to sort. Sorting only changes the view; the file keeps its order, and each row shows its position in the file while sorted.
- Drag a column header to move the column. The order is remembered per file and doesn't change the JSON.
- The search box shows rows whose name or values contain the text.
- The window reloads when the file changes on disk.

The sample data from the website is included. In the Package Manager, select Tunebook, open **Samples** and import **Game data**.

## How JSON is shown

- A top-level list or object is a section. Fields at the very top of the file are shown above the section list.
- The `name`, `label`, `title` or `id` field labels each row.
- Inside a row, a list of plain values (`"weakTo": ["Fire", "Ice"]`) is one cell, and a small object of plain values (`"position": { "x": 1, "y": 2 }`) becomes columns such as Position › X.
- A list of numbers, like an XP curve, shows as numbered rows with the numbers in a column.
- Fields that sit on a section itself, like a map's width and height, show above its table.
- A Unity asset path (`"Assets/Prefabs/Characters/Aria.prefab"`) shows as its file name. Click it to ping the asset in the Project window, or double-click to select it. A path with no asset behind it is shown in gray italics.
- A hex color (`"#FFD43B"`) shows with a color block.
- A number saved as text (`"125"`) in a number column gets a warning icon and is counted as a warning. A null shows as *null*.

## Coming next

1. Editing cells with Undo, and saving back to the file.
2. Highlight rules, warnings, gradients, footer totals and reference checks, using the same `.tunebook.json` rules file as the website.
3. Pins and charts.
4. Tables of ScriptableObject assets.

## License

MIT
