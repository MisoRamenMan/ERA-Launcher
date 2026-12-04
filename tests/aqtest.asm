; テスト用: src\airdeskq.inc を 1 フレームに 1 回呼び、QUIT が来たら終わるだけのプログラム (tests\FddEmu.cs の aq で動かす)
        output "build/AQTEST.BIN"
        org 8000h - 7
        db 0FEh
        dw start, last - 1, start
start:  call aq_init
.l:     halt
        call aq_tick
        jr nc,.l
        ret
        include "airdeskq.inc"
last:
