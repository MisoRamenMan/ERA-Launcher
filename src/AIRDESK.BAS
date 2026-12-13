10 ' ERA Launcher menu entry  (UTF-8 source. airdesk.ps1 converts it to MSX code)
12 ' the menu itself is the machine code AIRDESK.BIN (MSX2 SCREEN 7). It returns 9002h = 0 ESC / 1 run app (9003h ID, 900Ch title) / 2 no AIRDESK.CAT / 3 D key (start MSX-DOS)
14 ' AIRDESK.BIN uses 9000h-D680h. The memory top is kept at BFF0h-BFF1h (written before CLEAR, so it must stay clear of the Disk BASIC file buffers just below the memory top) and restored before running the app (else big apps get Out of memory)
20 KEY OFF:IF PEEK(&H2D)=0 THEN PRINT "ERA Launcher ﾊ MSX2 ｲｼﾞｮｳ ﾃﾞ ｳｺﾞｷﾏｽ":END
30 IF PEEK(&HFC4A)+PEEK(&HFC4B)*256!<54928! THEN PRINT "ﾒﾓﾘｶﾞ ﾀﾘﾏｾﾝ (ﾃﾞﾝｹﾞﾝｦ ｲﾚﾅｵｼﾃｸﾀﾞｻｲ)":END
35 POKE &HBFF0,PEEK(&HFC4A):POKE &HBFF1,PEEK(&HFC4B)
40 CLEAR 200,&H8FFF:DEFINT A-Z
50 SCREEN 7:COLOR 15,1,1:CLS:ON ERROR GOTO 300:BLOAD "AIRDESK.BIN",R:ON ERROR GOTO 0
60 R=PEEK(&H9002):A=&H9003:GOSUB 400:I$=S$:A=&H900C:GOSUB 400:T$=S$
70 SCREEN 0:WIDTH 40:COLOR 15,4,7:CLS
80 IF R=1 GOTO 200
85 IF R=3 GOTO 500
90 IF R=2 THEN KEY ON:PRINT "AIRDESK.CAT ｶﾞ ﾐﾂｶﾘﾏｾﾝ":PRINT "PC ﾉ ERA Launcher ﾃﾞ ﾗﾝﾁｬｰｦ ｲﾚﾃｸﾀﾞｻｲ":END
100 KEY ON:PRINT "RUN";CHR$(34);"AIRDESK.BAS";CHR$(34);" ﾃﾞ ﾗﾝﾁｬｰﾆ ﾓﾄﾞﾘﾏｽ":END
200 M$="ｷﾄﾞｳｼﾃｲﾏｽ..."
210 PRINT T$;" ｦ ";M$:CLEAR 200,PEEK(&HBFF0)+PEEK(&HBFF1)*256!
220 A=&H9003:GOSUB 400:F$=S$+".APP":ON ERROR GOTO 350:RUN F$
300 E=ERR:RESUME 310
310 SCREEN 0:WIDTH 40:COLOR 15,4,7:CLS:KEY ON:PRINT "AIRDESK.BIN ｦ ﾖﾐｺﾒﾏｾﾝ (ｴﾗｰ";E;")":PRINT "PC ﾉ ERA Launcher ﾃﾞ ﾗﾝﾁｬｰｦ ｲﾚﾅｵｼﾃｸﾀﾞｻｲ":END
350 E=ERR:RESUME 360
360 PRINT:PRINT F$;" ｦ ﾖﾐｺﾒﾏｾﾝ (ｴﾗｰ";E;")":PRINT "ﾅﾆｶ ｷｰｦ ｵｽﾄ ﾗﾝﾁｬｰﾆ ﾓﾄﾞﾘﾏｽ":K$=INPUT$(1):RUN "AIRDESK.BAS"
400 S$="":FOR K=0 TO 40:C=PEEK(A+K):IF C=0 THEN K=40 ELSE S$=S$+CHR$(C)
410 NEXT:RETURN
500 ' D key: start MSX-DOS from the first drive (A:-H:) that has NEXTOR.SYS or MSXDOS2.SYS
510 PRINT "MSX-DOS ｦ ｷﾄﾞｳｼﾃｲﾏｽ...":CLEAR 200,PEEK(&HBFF0)+PEEK(&HBFF1)*256!:D=65:N=0:ON ERROR GOTO 540
520 IF N=0 THEN S$="NEXTOR.SYS" ELSE S$="MSXDOS2.SYS"
530 OPEN CHR$(D)+":"+S$ FOR INPUT AS #1:CLOSE #1:ON ERROR GOTO 0:CALL CHDRV(CHR$(D)+":"):CALL CHDIR("\"):CALL SYSTEM("VER")
540 N=N+1:IF N>1 THEN N=0:D=D+1
550 IF D<73 THEN RESUME 520
560 RESUME 570
570 ON ERROR GOTO 0:KEY ON:PRINT "MSX-DOS ﾉ ﾌｧｲﾙ (NEXTOR.SYS) ｶﾞ ﾐﾂｶﾘﾏｾﾝ":END
