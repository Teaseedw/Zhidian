Triangle and Python bindings

This build uses the triangle 20250106 Python package from PyPI without local modifications. The Python binding is licensed under LGPL v3. The binding license is in engine/_internal/triangle-20250106.dist-info/LICENSE. GNU-GPL3.txt accompanies it. The wrapped triangulator has its own distribution conditions.

The Windows build places two upstream ZIP source snapshots in this directory. In a source checkout, build.ps1 fetches and verifies them unless already cached. To inspect or rebuild the binding, unpack triangle-binding-source.zip, then put the contents of the top-level folder of triangle-c-source.zip in its c subdirectory. See the upstream build instructions and pyproject.toml. The dynamic extension resides in engine/_internal/triangle.

Binding source
https://github.com/drufat/triangle/tree/595b43eb6682992a0b1012b9671bf860c0e6ae56

Triangle C source from the corresponding c submodule
https://github.com/drufat/triangle-c/tree/8b9e1046e5cddab1298d3204f10c93665836cf99

Triangle by Jonathan Richard Shewchuk
Copyright 1993, 1995, 1997, 1998, 2002, 2005 Jonathan Richard Shewchuk
The original notices and conditions are preserved in the C source archive. See triangle.c and README. Keep the notices intact. This package is intended for no-charge distribution. Commercial distribution requires separate arrangements with the author of Triangle.
https://www.cs.cmu.edu/~quake/triangle.html
