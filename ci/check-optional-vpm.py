#!/usr/bin/env python3
"""Orbiters.Toolkit.Editor.Vpm exists only in projects with VRChat's package resolver: every use of it in Editor/ must be
inside `#if MYAVATAR_VPM`, or the package does not compile in a project without one (0.10.3 to 0.11.11)."""
import re
import sys
from pathlib import Path

USE = re.compile(r"\bEditor\.Vpm\b|\b(?:Vpm[A-Z]\w+|DependencyPrompt|DependencyPlanView)\b")


def unguarded(text):
    stack = []
    for number, line in enumerate(text.splitlines(), 1):
        word = line.strip()
        if re.match(r"#\s*if\b", word):
            stack.append(bool(re.match(r"#\s*if\s+MYAVATAR_VPM\b(?!\s*\|\|)", word)))
        elif re.match(r"#\s*(else|elif)\b", word):
            stack[-1] = False
        elif re.match(r"#\s*endif\b", word):
            stack.pop()
        elif not any(stack) and USE.search(re.sub(r'"(?:\\.|[^"\\])*"', '""', line).split("//")[0]):
            yield number, word


root = Path(__file__).resolve().parent.parent / "Editor"
found = [f"{p.relative_to(root.parent)}:{n}: {w}" for p in sorted(root.rglob("*.cs")) for n, w in unguarded(p.read_text(encoding="utf-8-sig"))]
if found:
    sys.exit("Used outside #if MYAVATAR_VPM:\n" + "\n".join(found))
