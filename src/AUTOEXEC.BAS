10 ' ERA Launcher boot: open the launcher  (UTF-8 source. airdesk.ps1 converts it to MSX code)
12 ' (auto start of an app was removed 2026-12-14: the launcher always opens)
20 SCREEN 0:WIDTH 40:COLOR 15,4,4:KEY OFF:CLS
22 ' memory top at power on: <ID>.APP line 20 restores it when coming back from an app
24 ON ERROR GOTO 90:OPEN "AIRDESK.MEM" FOR OUTPUT AS #1:PRINT #1,PEEK(&HFC4A)+PEEK(&HFC4B)*256!:CLOSE #1
30 ON ERROR GOTO 0:RUN "AIRDESK.BAS"
90 RESUME 95
95 CLOSE:GOTO 30
