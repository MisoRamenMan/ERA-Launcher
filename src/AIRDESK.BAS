10 ' ERA Launcher menu entry  (UTF-8 source. airdesk.ps1 converts it to MSX code)
12 ' the menu itself is the machine code AIRDESK.BIN (MSX2 SCREEN 7, PCﾌｫﾙﾀﾞ screen too). It returns 9002h = 0 ESC / 1 run app (9003h ID, 900Ch title) / 2 no AIRDESK.CAT / 3 run AIRRUN.BAS from PCﾌｫﾙﾀﾞ (9003h RUN/COPY/FDD, 900Ch file)
14 ' AIRDESK.BIN uses 9000h-D680h. The memory top is kept at BFF0h-BFF1h (written before CLEAR, so it must stay clear of the Disk BASIC file buffers just below the memory top) and restored before running the app (else big apps get Out of memory)
20 KEY OFF:IF PEEK(&H2D)=0 THEN PRINT "ERA Launcher ﾊ MSX2 ｲｼﾞｮｳ ﾃﾞ ｳｺﾞｷﾏｽ":END
30 IF PEEK(&HFC4A)+PEEK(&HFC4B)*256!<54928! THEN PRINT "ﾒﾓﾘｶﾞ ﾀﾘﾏｾﾝ (ﾃﾞﾝｹﾞﾝｦ ｲﾚﾅｵｼﾃｸﾀﾞｻｲ)":END
35 POKE &HBFF0,PEEK(&HFC4A):POKE &HBFF1,PEEK(&HFC4B)
40 CLEAR 200,&H8FFF:DEFINT A-Z
50 SCREEN 7:COLOR 15,1,1:CLS:ON ERROR GOTO 300:BLOAD "AIRDESK.BIN",R:ON ERROR GOTO 0
60 R=PEEK(&H9002):A=&H9003:GOSUB 400:I$=S$:A=&H900C:GOSUB 400:T$=S$
70 SCREEN 0:WIDTH 40:COLOR 15,4,7:CLS
80 IF R=1 GOTO 200 ELSE IF R=3 GOTO 250
90 IF R=2 THEN KEY ON:PRINT "AIRDESK.CAT ｶﾞ ﾐﾂｶﾘﾏｾﾝ":PRINT "PC ﾉ ERA Launcher ﾃﾞ ﾗﾝﾁｬｰｦ ｲﾚﾃｸﾀﾞｻｲ":END
100 KEY ON:PRINT "RUN";CHR$(34);"AIRDESK.BAS";CHR$(34);" ﾃﾞ ﾗﾝﾁｬｰﾆ ﾓﾄﾞﾘﾏｽ":END
200 M$="ｷﾄﾞｳｼﾃｲﾏｽ...":IF I$="AIRPC" THEN M$="ﾋﾗｷﾏｽ..."
210 PRINT T$;" ｦ ";M$:CLEAR 200,PEEK(&HBFF0)+PEEK(&HBFF1)*256!
220 A=&H9003:GOSUB 400:F$=S$+".APP":ON ERROR GOTO 350:RUN F$
250 M$="ｦ ｷﾄﾞｳｼﾃｲﾏｽ...":IF I$="COPY" THEN M$="ｦ FDD ﾆ ｺﾋﾟｰｼﾏｽ..." ELSE IF I$="FDD" THEN M$="ｦ FDD ﾆ ｶｷｺﾐﾏｽ"+CHR$(13)+CHR$(10)+"FDD ﾘﾝｸｦ ｷﾄﾞｳｼﾃｲﾏｽ..."
260 PRINT T$:PRINT M$:CLEAR 200,PEEK(&HBFF0)+PEEK(&HBFF1)*256!:ON ERROR GOTO 370:RUN "AIRRUN.BAS"
300 E=ERR:RESUME 310
310 SCREEN 0:WIDTH 40:COLOR 15,4,7:CLS:KEY ON:PRINT "AIRDESK.BIN ｦ ﾖﾐｺﾒﾏｾﾝ (ｴﾗｰ";E;")":PRINT "PC ﾉ ERA Launcher ﾃﾞ ﾗﾝﾁｬｰｦ ｲﾚﾅｵｼﾃｸﾀﾞｻｲ":END
350 E=ERR:RESUME 360
360 PRINT:PRINT F$;" ｦ ﾖﾐｺﾒﾏｾﾝ (ｴﾗｰ";E;")":PRINT "ﾅﾆｶ ｷｰｦ ｵｽﾄ ﾗﾝﾁｬｰﾆ ﾓﾄﾞﾘﾏｽ":K$=INPUT$(1):RUN "AIRDESK.BAS"
370 E=ERR:RESUME 380
380 PRINT:PRINT "ｷﾄﾞｳ ﾃﾞｷﾏｾﾝ (ｴﾗｰ";E;")":PRINT "ﾅﾆｶ ｷｰｦ ｵｽﾄ PCﾌｫﾙﾀﾞﾆ ﾓﾄﾞﾘﾏｽ":K$=INPUT$(1):RUN "AIRPC.BAS"
400 S$="":FOR K=0 TO 40:C=PEEK(A+K):IF C=0 THEN K=40 ELSE S$=S$+CHR$(C)
410 NEXT:RETURN
