Set fso = CreateObject("Scripting.FileSystemObject")
Set sh  = CreateObject("WScript.Shell")
here = fso.GetParentFolderName(WScript.ScriptFullName)
launcher = fso.BuildPath(here, "Ray2RCS.cmd")
cmd = """" & launcher & """ --gui"
If WScript.Arguments.Count > 0 Then
    cmd = cmd & " """ & WScript.Arguments(0) & """"
End If
sh.Run cmd, 7, False
