; ===========================================================================
;  airdeskq.inc  -  ERA Launcher の「PC からアプリを終わらせる」に答える部品
;
;  PC (ERALauncher.exe) は AIRDESK.REQ に 1 行の依頼を書き、AIRDESK.STS の返事を待つ。
;    "AIRDESK <番号> QUIT"      -> "AIRDESK <番号> OK"   と答え、アプリは終わる
;    "AIRDESK <番号> HOLD <秒>" -> "AIRDESK <番号> HOLD" と答え、その間 AIRDESK.REQ を読まない
;                                  (PC が大きなファイルを書き込む間。読み込みと重なると ESERAMair が止まることがあるため)
;    ほか (RUN など)            -> "AIRDESK <番号> BUSY" (アプリが動いていると PC に伝える)
;  起動したときに残っていた依頼と、前と同じ番号の依頼は無視する。
;
;  使い方 (アプリに include する。ほかのラベルとぶつからないよう aq_ で始まる名前だけを使う):
;     起動したら            call aq_init     ; 残っていた依頼を覚えるだけ (実行しない)
;     1 フレームに 1 回     call aq_tick     ; 120 回 (約 2 秒) ごとに AIRDESK.REQ を読む
;                           jp   c,終わる    ; Cy=1: QUIT が来た (返事は書いてある)
;  ファイルは BDOS (F37Dh, Disk BASIC から呼べる口) で読み書きする。DTA を書き換え、
;  A BC DE HL を壊す。ファイルがない・読めないときは何もしない。
;  MSX-DOS2 で動いているとき (SD Mapper などでメモリが増えると Nextor は DOS2 になる) は、読み書きの前後に
;  DOS2 が覚えている FAT やフォルダを捨てる (aq_flush)。ESERAMair のディスクは PC からも書き換わるので、
;  古い覚えのまま書くと、PC が書いたファイルを壊すことがある (2026-12-13 に AUTOEXEC.BAS が読めなくなった)。
;  ほかのファイルを読み書きするアプリも、ESERAMair のディスクなら前後で call aq_flush するとよい。
; ===========================================================================

AQ_BDOS     equ 0F37Dh
AQ_OPEN     equ 0Fh
AQ_CLOSE    equ 10h
AQ_CREATE   equ 16h
AQ_SETDTA   equ 1Ah
AQ_WRBLK    equ 26h
AQ_RDBLK    equ 27h
AQ_FRAMES   equ 120
AQ_DOSVER   equ 6Fh
AQ_FLUSH    equ 5Fh
AQ_REQMAX   equ 63

aq_init:
        ld      a,1
        ld      (aq_boot),a
        ld      (aq_cnt),a
        xor     a
        ld      (aq_hold),a
        ld      (aq_last),a
        call    aq_poll
        or      a
        ret

aq_tick:
        ld      hl,aq_cnt
        dec     (hl)
        jr      z,.go
        or      a
        ret
.go:    ld      (hl),AQ_FRAMES
        ; そのまま aq_poll へ

; AIRDESK.REQ を読んで答える -> Cy=1: QUIT
aq_poll:
        ld      a,(aq_hold)
        or      a
        jr      z,.rd
        dec     a
        ld      (aq_hold),a
        or      a
        ret
.rd:    call    aq_read
        ld      hl,aq_boot
        ld      a,(hl)
        ld      (aq_first),a
        ld      (hl),0
        jr      c,.no
        ld      hl,aq_buf
        ld      de,aq_s_magic
        call    aq_match
        jr      nz,.no
        ld      de,aq_seq       ; 番号を aq_seq へ (8 文字まで)
        ld      b,8
.s:     ld      a,(hl)
        cp      '!'
        jr      c,.se
        ld      (de),a
        inc     hl
        inc     de
        djnz    .s
.se:    xor     a
        ld      (de),a
        push    hl
        ld      hl,aq_seq       ; 前と同じ番号なら処理済み
        ld      de,aq_last
.c:     ld      a,(de)
        cp      (hl)
        jr      nz,.new
        inc     hl
        inc     de
        or      a
        jr      nz,.c
        pop     hl
.no:    or      a
        ret
.new:   ld      hl,aq_seq
        ld      de,aq_last
        ld      bc,9
        ldir
        pop     hl
        ld      a,(aq_first)    ; 起動したときに残っていた依頼
        or      a
        jr      nz,.no
.sp:    ld      a,(hl)
        cp      ' '
        jr      nz,.cmd
        inc     hl
        jr      .sp
.cmd:   ld      de,aq_s_quit
        call    aq_match
        jr      z,.quit
        ld      de,aq_s_hold
        call    aq_match
        jr      z,.hold
        ld      hl,aq_s_busy
        call    aq_answer
        jr      .no
.quit:  ld      hl,aq_s_ok
        call    aq_answer
        scf
        ret
.hold:  ld      a,(hl)
        cp      ' '
        jr      nz,.h0
        inc     hl
        jr      .hold
.h0:    ld      de,0            ; 秒数 (10 進)
.d:     ld      a,(hl)
        sub     '0'
        jr      c,.de
        cp      10
        jr      nc,.de
        push    hl
        ld      h,d
        ld      l,e
        add     hl,hl
        add     hl,hl
        add     hl,de
        add     hl,hl           ; x10
        ld      e,a
        ld      d,0
        add     hl,de
        ex      de,hl
        pop     hl
        inc     hl
        jr      .d
.de:    srl     d               ; 2 秒ごとに見るので、回数 = 秒 / 2 + 1 (255 まで)
        rr      e
        inc     de
        ld      a,d
        or      a
        ld      a,e
        jr      z,.h
        ld      a,255
.h:     ld      (aq_hold),a
        ld      hl,aq_s_hold
        call    aq_answer
        jr      .no

; DE の文字列が HL の先頭と一致 -> Z, HL は一致部分の後ろへ。不一致は NZ
aq_match:
        push    hl
.l:     ld      a,(de)
        or      a
        jr      z,.ok
        cp      (hl)
        jr      nz,.ng
        inc     hl
        inc     de
        jr      .l
.ok:    inc     sp
        inc     sp
        ret
.ng:    pop     hl
        ld      a,1
        or      a
        ret

; HL の文字列を DE へ (0 まで)。DE は 0 の位置で返る
aq_strcpy:
        ld      a,(hl)
        ld      (de),a
        or      a
        ret     z
        inc     hl
        inc     de
        jr      aq_strcpy

; HL = 返事 -> AIRDESK.STS に "AIRDESK <番号> <返事>" CR LF
aq_answer:
        push    hl
        call    aq_flush
        ld      hl,aq_s_magic
        ld      de,aq_buf
        call    aq_strcpy
        ld      hl,aq_seq
        call    aq_strcpy
        ld      a,' '
        ld      (de),a
        inc     de
        pop     hl
        call    aq_strcpy
        ex      de,hl
        ld      (hl),13
        inc     hl
        ld      (hl),10
        inc     hl
        ld      de,aq_buf
        or      a
        sbc     hl,de
        push    hl              ; 長さ
        ld      hl,aq_n_sts
        call    aq_fcb
        ld      c,AQ_CREATE
        call    AQ_BDOS
        pop     hl
        or      a
        ret     nz
        push    hl
        call    aq_setup
        pop     hl
        ld      de,aq_fcbuf
        ld      c,AQ_WRBLK
        call    AQ_BDOS
        ld      de,aq_fcbuf
        ld      c,AQ_CLOSE
        call    AQ_BDOS
        jp      aq_flush

; AIRDESK.REQ を aq_buf へ (0 で終わる) -> Cy=読めない
aq_read:
        call    aq_flush
        ld      hl,aq_n_req
        call    aq_fcb
        ld      c,AQ_OPEN
        call    AQ_BDOS
        or      a
        scf
        ret     nz
        call    aq_setup
        ld      hl,AQ_REQMAX
        ld      c,AQ_RDBLK
        call    AQ_BDOS
        push    hl
        ld      de,aq_fcbuf
        ld      c,AQ_CLOSE
        call    AQ_BDOS
        pop     hl
        ld      a,l
        or      a
        scf
        ret     z
        ld      e,a
        ld      d,0
        ld      hl,aq_buf
        add     hl,de
        ld      (hl),0
        or      a
        ret

; DOS2 なら、覚えている FAT・フォルダ・中身を書き出してから捨てる (_FLUSH B=FFh すべてのドライブ, D=FFh 捨てる)。
;  DOS1 では何もしない (DOS1 は覚えておかない)。A BC DE を壊す
aq_flush:
        ld      a,(aq_dos)
        or      a
        jr      nz,.k
        ld      b,0             ; DOS1 では B が変わらない
        ld      c,AQ_DOSVER
        call    AQ_BDOS
        ld      a,b
        cp      2
        ld      a,1
        jr      c,.s
        inc     a
.s:     ld      (aq_dos),a
.k:     cp      2
        ret     nz
        push    hl
        ld      b,0FFh
        ld      d,0FFh
        ld      c,AQ_FLUSH
        call    AQ_BDOS
        pop     hl
        ret

; HL = 11 文字のファイル名 -> FCB を作り、DE = FCB
;  ドライブは A: (ESERAMair) に決めておく。SD カードのフォルダに移って動くアプリ (ランチャーの「SD カードへ移す」) でも、
;  PC が ESERAMair に書いた依頼を読めるように
aq_fcb:
        ld      de,aq_fcbuf
        ld      a,1
        ld      (de),a
        inc     de
        ld      bc,11
        ldir
        xor     a
        ld      b,37 - 12
.z:     ld      (de),a
        inc     de
        djnz    .z
        ld      de,aq_fcbuf
        ret

; レコード長 1・先頭から・DTA = aq_buf。DE = FCB で返る
aq_setup:
        ld      hl,1
        ld      (aq_fcbuf + 0Eh),hl
        dec     hl
        ld      (aq_fcbuf + 21h),hl
        ld      (aq_fcbuf + 23h),hl
        ld      de,aq_buf
        ld      c,AQ_SETDTA
        call    AQ_BDOS
        ld      de,aq_fcbuf
        ret

aq_n_req:   db "AIRDESK REQ"
aq_n_sts:   db "AIRDESK STS"
aq_s_magic: db "AIRDESK ", 0
aq_s_quit:  db "QUIT", 0
aq_s_hold:  db "HOLD", 0
aq_s_busy:  db "BUSY", 0
aq_s_ok:    db "OK", 0
aq_dos:     db 0                ; 0 = まだ調べていない、1 = DOS1、2 = DOS2
aq_boot:    db 0
aq_first:   db 0
aq_cnt:     db 0
aq_hold:    db 0
aq_seq:     ds 9, 0
aq_last:    ds 9, 0
aq_buf:     ds AQ_REQMAX + 1, 0
aq_fcbuf:   ds 37, 0
