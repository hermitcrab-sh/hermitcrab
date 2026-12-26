---
"HermitCrab": minor
---

A `folder` item puts one of Windows' own folders (Desktop, Documents, Downloads, Music, Pictures, Videos) somewhere other than the home folder, such as C:\Data\Documents, or says where Dropbox's folder should be. HermitCrab checks each one, and a fix moves Windows' folders through a chezmoi script that reads them from the spec, linking PowerShell's profile folders back to where chezmoi keeps them; Dropbox's folder is checked, and the fix says how to move it in Dropbox. Shell setup now finds PowerShell's profile under wherever Windows has Documents, OneDrive's included, instead of assuming ~\Documents. YamlDotNet is now 18.1.2, past a stack-exhaustion advisory.