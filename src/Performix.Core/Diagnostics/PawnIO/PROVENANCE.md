# PawnIO IntelMSR module

Copyright (C) 2025 namazso <admin@namazso.eu>. Licensed under LGPL-2.1-or-later.
See the accompanying COPYING file for the license and warranty disclaimer.

Performix embeds the unmodified, signed IntelMSR.bin from the
[PawnIO.Modules 0.2.12 release](https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.12).
The installed PawnIO driver and PawnIOLib.dll are separate prerequisites and are not bundled.
The upstream module supports writes. Performix calls only its read operation.

| File | SHA-256 |
| --- | --- |
| release_0_2_12.zip | 09698897CE19B92F1043A2E322CFCF0B1FE823E0B576971B178A65244FB0AF9D |
| IntelMSR.bin | 30A5A302283DE1E080DFEE99E686ECA91D7E53E911095CB91A320FB961F1CE12 |

IntelMSR-source.zip contains the unmodified IntelMSR.p, include files, and build
workflow from [the matching source tree](https://github.com/namazso/PawnIO.Modules/tree/40a95f0c812b09f78e05b2d5aa4614cbcef67b0a).
The upstream workflow uses pawncc 4.1.7152. Its compiler packages are in the
upstream `_pawn` directory. Rebuilding the module produces unsigned bytecode.
The driver requires a signed module. To rebuild Performix with another signed
version, replace IntelMSR.bin and update the module digest in CpuMsrReader.cs.
