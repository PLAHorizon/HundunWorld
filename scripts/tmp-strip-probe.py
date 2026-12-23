import pathlib

files = [
    "HundunWorld/Source/Game/Equipment/EquipmentDatabase.cs",
    "HundunWorld/Source/Game/Character/CharacterEquipmentManager.cs",
    "HundunWorld/Source/Game/Network/MessageHandlers/RoleEquipmentSyncHandler.cs",
    "HundunWorld/Source/Game/UI/Ink/Components/CharacterPreview3D.cs",
]
marker = "EquipmentProceduralVisuals.Probe("

for f in files:
    p = pathlib.Path(f)
    s = p.read_text(encoding="utf-8")
    count = 0
    while True:
        i = s.find(marker)
        if i < 0:
            break
        # walk to start of line
        start = s.rfind("\n", 0, i) + 1
        depth = 0
        j = i + len(marker) - 1
        in_str = False
        quote = ""
        while j < len(s):
            c = s[j]
            if in_str:
                if c == "\\":
                    j += 2
                    continue
                if c == quote:
                    in_str = False
            else:
                if c in "\"'":
                    in_str = True
                    quote = c
                elif c == "(":
                    depth += 1
                elif c == ")":
                    depth -= 1
                    if depth == 0:
                        j += 1
                        break
            j += 1
        # skip trailing ';' and whitespace/newline
        while j < len(s) and s[j] in " \t;":
            j += 1
        if j < len(s) and s[j] == "\r":
            j += 1
        if j < len(s) and s[j] == "\n":
            j += 1
        # if the statement is a `return Probe(...)` style, keep as is - not present here
        s = s[:start] + s[j:]
        count += 1
    p.write_text(s, encoding="utf-8")
    print(f, count)
