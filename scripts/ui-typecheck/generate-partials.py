"""Declare the members the WinUI XAML compiler would generate, for type checking only."""
import pathlib
import re
import sys
import xml.etree.ElementTree as ET

X = "{http://schemas.microsoft.com/winfx/2006/xaml}"
source, target = map(pathlib.Path, sys.argv[1:])
output = ["#nullable enable", "#pragma warning disable CS0649, CS8618",
          "using Microsoft.UI.Xaml;", "using Microsoft.UI.Xaml.Controls;"]
for path in sorted(source.glob("*.xaml")):
    root = ET.parse(path).getroot()
    name = root.get(X + "Class")
    if not name:
        continue
    namespace, cls = name.rsplit(".", 1)
    fields, handlers = [], []
    for node in root.iter():
        kind = node.tag.rsplit("}", 1)[-1]
        if node.get(X + "Name"):
            fields.append(f"    private {kind} {node.get(X + 'Name')};")
        for attribute, value in node.attrib.items():
            # A missing or mistyped handler must fail here as it would on Windows.
            if re.fullmatch(r"Click|\w+Changed|ItemInvoked|\w+Tapped|Loaded|Unloaded", attribute):
                handlers.append(f"        (({kind})null!).{attribute} += {value};")
    output += [f"namespace {namespace} {{", f"public partial class {cls} {{", *fields,
               "    private void InitializeComponent() {", *handlers, "    }", "}", "}"]
target.parent.mkdir(parents=True, exist_ok=True)
target.write_text("\n".join(output) + "\n", encoding="utf-8")
