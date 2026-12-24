using System.Collections.Generic;

namespace Knossos.NET.Views.TouchUI;

internal sealed record TouchKey(int Code, string Name)
{
    internal static IReadOnlyList<TouchKey> CreateList()
    {
        var keys = new List<TouchKey>();
        for (var key = 'A'; key <= 'Z'; key++) keys.Add(new(1004 + key - 'A', key.ToString()));
        for (var key = 1; key <= 9; key++) keys.Add(new(1029 + key, key.ToString()));
        keys.Add(new(1039, "0"));
        for (var key = 1; key <= 12; key++) keys.Add(new(1057 + key, $"F{key}"));
        keys.AddRange([
            new(1040, "Enter"), new(1041, "Escape"), new(1042, "Backspace"), new(1043, "Tab"), new(1044, "Space"),
            new(1045, "Minus"), new(1046, "Equals"), new(1047, "Left bracket"), new(1048, "Right bracket"),
            new(1049, "Backslash"), new(1051, "Semicolon"), new(1052, "Apostrophe"), new(1053, "Grave"),
            new(1054, "Comma"), new(1055, "Period"), new(1056, "Slash"), new(1057, "Caps Lock"),
            new(1072, "Pause"), new(1073, "Insert"), new(1074, "Home"), new(1075, "Page Up"), new(1076, "Delete"),
            new(1077, "End"), new(1078, "Page Down"), new(1079, "Right arrow"), new(1080, "Left arrow"),
            new(1081, "Down arrow"), new(1082, "Up arrow"), new(1084, "Numpad divide"), new(1085, "Numpad multiply"),
            new(1086, "Numpad minus"), new(1087, "Numpad plus"), new(1088, "Numpad Enter"),
            new(1098, "Numpad 0"), new(1099, "Numpad period"), new(1224, "Left Ctrl"), new(1225, "Left Shift"),
            new(1226, "Left Alt"), new(1227, "Left GUI"), new(1228, "Right Ctrl"), new(1229, "Right Shift"),
            new(1230, "Right Alt"), new(1231, "Right GUI"), new(2001, "Left mouse"), new(2002, "Middle mouse"), new(2003, "Right mouse")
        ]);
        for (var key = 1; key <= 9; key++) keys.Add(new(1088 + key, $"Numpad {key}"));
        keys.AddRange([
            new(1, "Escape (bridge)"), new(2, "F3 (bridge)"), new(3, "Alt+M (bridge)"), new(4, "Alt+H (bridge)"),
            new(5, "Alt+J (bridge)"), new(6, "Alt+A (bridge)"), new(7, "F1 (bridge)"), new(8, "F2 (bridge)"),
            new(9, "F4 (bridge)"), new(10, "0 (bridge)"), new(11, "Alt (bridge)"), new(12, "J (bridge)"),
            new(20, "Space (bridge)"), new(21, "Ctrl (bridge)"), new(22, "Cycle primary (bridge)"), new(23, "Cycle secondary (bridge)"),
            new(30, "Y (bridge)"), new(31, "H (bridge)"), new(32, "B (bridge)"), new(33, "E (bridge)"), new(34, "F (bridge)"),
            new(35, "T (bridge)"), new(36, "S (bridge)"), new(40, "Tab (bridge)"), new(41, "Plus (bridge)"), new(42, "Minus (bridge)"),
            new(43, "Q (bridge)"), new(44, "X (bridge)"), new(45, "M (bridge)"), new(46, "A (bridge)"), new(47, "Z (bridge)"),
            new(48, "Backslash (bridge)"), new(49, "Backspace (bridge)"), new(50, "C (bridge)")
        ]);
        for (var key = 1; key <= 9; key++) keys.Add(new(50 + key, $"{key} (bridge)"));
        return keys;
    }
}
