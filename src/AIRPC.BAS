10 ' ERA Launcher: PC folder entry (UTF-8 source. ERA Launcher converts it to MSX code)
12 ' the PCﾌｫﾙﾀﾞ screen itself is in the launcher machine code AIRDESK.BIN (airfiler.inc). AIRRUN.BAS comes back here
14 ' writes "PC" to BFF2h-BFF3h, then AIRDESK.BIN opens the PCﾌｫﾙﾀﾞ screen instead of the launcher list
20 IF PEEK(&HFC4A)+PEEK(&HFC4B)*256!<54928! THEN RUN "AIRDESK.BAS"
30 POKE &HBFF2,80:POKE &HBFF3,67:RUN "AIRDESK.BAS"
