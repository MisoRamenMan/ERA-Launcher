; ===========================================================================
;  FDDLINK.BIN  -  ERA Launcher FDD リンク (DSK イメージ <-> 実 FDD)
;
;  PC (airdesk.ps1 fdd-write / fdd-read) からの依頼で、ESERAMair 経由で
;  DSK イメージを実 FDD に書き込む / 実 FDD を DSK イメージに吸い出す。
;  ESERAMair の空きに 720KB を丸ごと置かなくて済むよう、PC と MSX が
;  DCPY.DAT (最大 288 セクタ = 144KB) をやり取りしながら少しずつ進める。
;
;  FDD は「Nextor ではない (MSX-DOS の) ドライバのドライブ」として探す
;  (ドライブ文字は構成で変わるので使わない)。
;
;  PC -> MSX  DCPY.REQ  "FDDLINK <seq> <命令> <数>..."   (数は 10 進)
;     INFO                        FDD の 0 セクタを読み、総セクタ数とメディア ID を返す
;     WRITE <k> <first> <count> <total>   DCPY.DAT の count セクタを first から FDD に書く
;                                 (first = 0 のときは FDD の総セクタ数を確かめ、MSX で確認してから)
;     READ  <k> <first> <count>   FDD の first から count セクタを DCPY.DAT に書く
;     FORMAT <n>                  n = 0: フォーマットの選択肢を返す (CHOICES <文字列>、改行は |)
;                                 n = 1..9: MSX で確認してから、その形式で FDD をフォーマット
;                                 (Nextor の _FORMAT。使えなければディスク ROM の DSKFMT を直接呼ぶ)
;     PING                        動いていれば DONE を返す
;     QUIT                        DONE を返して終わる (BASIC に戻り、ランチャーが開く)
;  MSX -> PC  DCPY.STS  "FDDLINK <seq> <結果>"
;     DONE / INFO <total> <media> / CHOICES <文字列> / BUSY CONFIRM / ABORT / ERR <理由> [<数>]
;     READY (起動したとき。seq は起動時に残っていた依頼の番号)
;  起動時に残っている DCPY.REQ は実行しない (起動後に来た依頼だけ)。
;
;  ファイルは DOS1 の FCB の関数で読み書きする (BASIC から起動した環境では
;  ハンドルの関数で書けなかったため)。FDD は絶対セクタの読み書き (2Fh / 30h)。
;
;  起動 (Disk BASIC / Nextor の BASIC):
;     CLEAR 200,&H8FFF : BLOAD "FDDLINK.BIN",R
; ===========================================================================

RDSLT       equ 000Ch
CALSLT      equ 001Ch
CHSNS       equ 009Ch
CHGET       equ 009Fh
CHPUT       equ 00A2h
KILBUF      equ 0156h
BDOS        equ 0F37Dh      ; Disk BASIC からの BDOS 呼び出し口
DISKVE      equ 0F323h      ; ディスクエラー処理ルーチンへのポインタのポインタ

F_OPEN      equ 0Fh
F_CLOSE     equ 10h
F_CREATE    equ 16h
_CURDRV     equ 19h
F_SETDTA    equ 1Ah
F_WRBLK     equ 26h
F_RDBLK     equ 27h
F_RDABS     equ 2Fh
F_WRABS     equ 30h
_FORMAT     equ 67h
_GDRVR      equ 78h
_GDLI       equ 79h

BUF         equ 9000h       ; セクタの置き場 (CLEAR 200,&H8FFF で空ける)
BUFSEC      equ 18          ; 一度に読み書きするセクタ数 (2DD の 1 シリンダ)
TRIES       equ 3           ; FDD の読み書きの試行回数
FMTLEN      equ 9216        ; フォーマットの作業領域の大きさ (BUF から)
D_CHOICE    equ 4019h       ; ディスク ROM: フォーマットの選択肢の文字列
D_DSKFMT    equ 401Ch       ; ディスク ROM: フォーマット

        output "build/FDDLINK.BIN"
        org 0C000h - 7
        db 0FEh
        dw start, last - 1, start

start:
        ld (save_sp),sp
        ld hl,(DISKVE)
        ld (old_diskve),hl
        ld hl,diskve_ptr
        ld (DISKVE),hl
        call KILBUF
        ld hl,s_title
        call puts

        ; ---- ドライブを探す
        ld c,_CURDRV
        call BDOS
        ld (curdrv),a
        call find_fdd
        ld (fdd),a
        cp 0FFh
        jr nz,.have
        ld hl,s_nofdd
        call puts
        call CHGET
        jp exit
.have:  ld hl,s_fdd
        call puts
        ld a,(fdd)
        add a,'A'
        call CHPUT
        ld hl,s_air
        call puts
        ld a,(curdrv)
        add a,'A'
        call CHPUT
        ld hl,s_colon
        call puts

        ; 起動時に残っている依頼は実行しない
        ld hl,0
        ld (lastseq),hl
        call read_req
        jr nz,.ready
        ld hl,(seq)
        ld (lastseq),hl
        ; 起動したことを PC に知らせる (PC から起動したとき、これを待ってから依頼を出す)
.ready: call sts_begin
        ld hl,s_r_ready
        call app_str
        call sts_end

; ---------------------------------------------------------------------------
main:   ld hl,s_wait
        call puts
.wait:  ld b,60                 ; 約 1 秒ごとに依頼を見る
.frm:   ei
        halt
        call esc_pressed
        jp z,exit
        djnz .frm
        call read_req
        jr nz,.wait
        ld hl,(seq)
        ld de,(lastseq)
        or a
        sbc hl,de
        jr z,.wait
        ld hl,(seq)
        ld (lastseq),hl
        ; 命令
        ld hl,cmd
        ld de,c_write
        call streq
        jr z,.w
        ld hl,cmd
        ld de,c_read
        call streq
        jr z,.r
        ld hl,cmd
        ld de,c_info
        call streq
        jr z,.i
        ld hl,cmd
        ld de,c_format
        call streq
        jr z,.f
        ld hl,cmd
        ld de,c_ping
        call streq
        jr z,.p
        ld hl,cmd
        ld de,c_quit
        call streq
        jr z,.q
        ld hl,s_e_cmd
        call sts_err0
        jr main
.f:     call cmd_format
        jr main
.p:     call sts_begin              ; PING: 動いているかの確認
        ld hl,s_r_done
        call app_str
        call sts_end
        jp main
.q:     call sts_begin              ; QUIT: 終わってランチャーに戻る
        ld hl,s_r_done
        call app_str
        call sts_end
        jp exit
.w:     call cmd_write
        jp main
.r:     call cmd_read
        jp main
.i:     call cmd_info
        jp main

exit:   ld hl,(old_diskve)
        ld (DISKVE),hl
        call KILBUF
        ld sp,(save_sp)
        ret

; ---------------------------------------------------------------------------
; INFO: FDD の 0 セクタ (BPB) を読み、総セクタ数とメディア ID を返す
cmd_info:
        ld hl,s_info
        call puts
        call read_boot
        jp nz,sts_err_read
        call sts_begin
        ld hl,s_r_info
        call app_str
        ld hl,(BUF + 13h)
        call app_num
        ld a,' '
        call app_chr
        ld a,(BUF + 15h)
        ld l,a
        ld h,0
        call app_num
        jp sts_end

; ---------------------------------------------------------------------------
; WRITE k first count total
cmd_write:
        ld hl,(arg1)
        ld a,h
        or l
        jr nz,.go
        ; 最初の分: FDD のフォーマット (総セクタ数) を確かめてから、MSX で確認する
        call read_boot
        jp nz,sts_err_read
        ld hl,(BUF + 13h)
        ld de,(arg3)
        or a
        sbc hl,de
        jr z,.fmt_ok
        call sts_begin
        ld hl,s_r_format
        call app_str
        ld hl,(BUF + 13h)
        call app_num
        call sts_end
        ld hl,s_badfmt
        jp puts
.fmt_ok:
        call sts_begin
        ld hl,s_r_confirm
        call app_str
        call sts_end
        ld hl,s_confirm1
        call puts
        ld a,(fdd)
        add a,'A'
        call CHPUT
        ld hl,s_confirm2
        call puts
        call KILBUF
.key:   call CHGET
        cp 13
        jr z,.go
        cp 27
        jr nz,.key
        jp sts_abort
.go:    ld hl,s_writing
        call puts
        ld hl,fn_dat
        call fcb_open
        jr z,.opened
        ld hl,s_e_nodata
        jp sts_err0
.opened:
        call xfer_init
.loop:  call xfer_next             ; A = 今回のセクタ数 (0 = おわり)
        or a
        jr z,.done
        ld l,a
        ld h,0
        ld de,fcb
        ld c,F_RDBLK
        call BDOS
        ld a,(nsec)
        cp l
        jr z,.rd_ok
        call fcb_close
        ld hl,s_e_short
        jp sts_err0
.rd_ok: ld b,TRIES
.try:   push bc
        call disk_prep
        ld de,(cursec)
        ld a,(nsec)
        ld h,a
        ld a,(fdd)
        ld l,a
        ld c,F_WRABS
        call BDOS
        call disk_check
        pop bc
        jr z,.wr_ok
        djnz .try
        call fcb_close
        ld hl,s_e_write
        jp sts_err_sec
.wr_ok: call xfer_step
        call esc_pressed
        jr nz,.loop
        call fcb_close
        jp sts_abort
.done:  call fcb_close
        jp sts_done

; ---------------------------------------------------------------------------
; READ k first count
cmd_read:
        ld hl,s_reading
        call puts
        ld hl,fn_dat
        call fcb_create
        jr z,.made
        ld hl,s_e_create
        jp sts_err0
.made:  call xfer_init
.loop:  call xfer_next
        or a
        jr z,.done
        ld b,TRIES
.try:   push bc
        call disk_prep
        ld de,(cursec)
        ld a,(nsec)
        ld h,a
        ld a,(fdd)
        ld l,a
        ld c,F_RDABS
        call BDOS
        call disk_check
        pop bc
        jr z,.rd_ok
        djnz .try
        call fcb_close
        ld hl,s_e_read
        jp sts_err_sec
.rd_ok: ld a,(nsec)
        ld l,a
        ld h,0
        ld de,fcb
        ld c,F_WRBLK
        call BDOS
        or a
        jr z,.wr_ok
        call fcb_close
        ld hl,s_e_full
        jp sts_err0
.wr_ok: call xfer_step
        call esc_pressed
        jr nz,.loop
        call fcb_close
        jp sts_abort
.done:  call fcb_close
        jp sts_done

; ---------------------------------------------------------------------------
; FORMAT n: n = 0 なら選択肢を返す、1..9 ならその形式で FDD をフォーマット
cmd_format:
        ld hl,(arg0)
        ld a,h
        or a
        jr nz,.bad
        ld a,l
        cp 10
        jr c,.n_ok
.bad:   ld hl,s_e_choice
        jp sts_err0
.n_ok:  ld (fmtsel),a
        or a
        jp nz,.fmt
        ; ---- 選択肢を返す
        ld hl,s_choices
        call puts
        call get_choice         ; B = スロット, HL = 文字列 (0 = 選択肢なし)
        push hl
        push bc
        call sts_begin
        ld hl,s_r_choices
        call app_str
        pop bc
        pop hl
        ld a,h
        or l
        jp z,sts_end
        ld c,200                ; 長すぎる文字列は切る
.cl:    call rd_slot
        or a
        jp z,sts_end
        inc hl
        cp 10
        jr z,.cn
        cp 13
        jr nz,.cp
        ld a,'|'
.cp:    call app_chr
.cn:    dec c
        jr nz,.cl
        jp sts_end

        ; ---- フォーマット (MSX で確認してから)
.fmt:   call sts_begin
        ld hl,s_r_confirm
        call app_str
        call sts_end
        ld hl,s_fconfirm1
        call puts
        ld a,(fdd)
        add a,'A'
        call CHPUT
        ld hl,s_fconfirm2
        call puts
        call KILBUF
.key:   call CHGET
        cp 13
        jr z,.go
        cp 27
        jr nz,.key
        jp sts_abort
.go:    ld hl,s_formatting
        call puts
        call get_choice         ; どちらの方法を使うか決める (fmtnx)
        call disk_prep
        ld a,(fmtnx)
        or a
        jr z,.rom
        ; Nextor の _FORMAT
        ld a,(fdd)
        inc a
        ld b,a                  ; 1 = A:
        ld a,(fmtsel)
        ld hl,BUF
        ld de,FMTLEN
        ld c,_FORMAT
        call BDOS
        or a
        jr nz,.fail
        ld a,(errflag)
        or a
        jr z,.ok
        ld a,(errcode)
        jr .fail
        ; ディスク ROM の DSKFMT を直接呼ぶ (Cy = 失敗、A = エラーの種類)
.rom:   ld a,(fdd_slot)
        ld h,a
        ld l,0
        push hl
        pop iy
        ld ix,D_DSKFMT
        ld a,(fdd_rel)
        ld d,a
        ld a,(fmtsel)
        ld hl,BUF
        ld bc,FMTLEN
        call CALSLT
        ei
        jr c,.fail
.ok:    jp sts_done
.fail:  ld (errcode),a
        call sts_begin
        ld hl,s_r_fmtfail
        call app_str
        ld a,(errcode)
        ld l,a
        ld h,0
        call app_num
        call sts_end
        ld hl,s_fmtfail
        jp show_err

; フォーマットの選択肢を調べる: B = 文字列のスロット, HL = 文字列のアドレス (0 = 選択肢なし)
;  Nextor の _FORMAT で取れたら fmtnx = 1、取れなければディスク ROM の CHOICE を呼んで fmtnx = 0
get_choice:
        xor a
        ld (fmtnx),a
        ld a,(fdd)
        inc a
        ld b,a
        xor a
        ld c,_FORMAT
        call BDOS
        or a
        jr nz,.rom
        ld a,h
        or l
        jr z,.rom
        ; それらしい文字列か確かめる (先頭が '1'、CR、LF のどれか)
        push hl
        push bc
        call rd_slot
        pop bc
        pop hl
        cp '1'
        jr z,.nx
        cp 13
        jr z,.nx
        cp 10
        jr nz,.rom
.nx:    ld a,1
        ld (fmtnx),a
        ret
.rom:   ld a,(fdd_slot)
        ld h,a
        ld l,0
        push hl
        pop iy
        ld ix,D_CHOICE
        call CALSLT
        ei
        ld a,(fdd_slot)
        ld b,a
        ret

; スロット B のアドレス HL の 1 バイトを A に (BC, HL はそのまま)
rd_slot:
        ld a,h
        cp 0C0h
        jr c,.slt
        ld a,(hl)               ; ページ 3 は今の RAM
        ret
.slt:   push bc
        push de
        push hl
        ld a,b
        call RDSLT
        ei
        pop hl
        pop de
        pop bc
        ret

; ---- 転送の共通部分
;  開いた DCPY.DAT をレコード長 512 にし、cursec = first, left = count
xfer_init:
        ld hl,512
        ld (fcb + 0Eh),hl
        ld hl,(arg1)
        ld (cursec),hl
        ld hl,(arg2)
        ld (left),hl
        ld de,BUF
        ld c,F_SETDTA
        call BDOS
        jp show_progress

; 今回のセクタ数 nsec = min(left, BUFSEC) を A に
xfer_next:
        ld hl,(left)
        ld a,h
        or a
        ld a,BUFSEC
        jr nz,.set
        ld a,l
        cp BUFSEC
        jr c,.set
        ld a,BUFSEC
.set:   ld (nsec),a
        ret

xfer_step:
        ld a,(nsec)
        ld e,a
        ld d,0
        ld hl,(cursec)
        add hl,de
        ld (cursec),hl
        ld hl,(left)
        or a
        sbc hl,de
        ld (left),hl
        ; fall through
show_progress:
        ld a,13
        call CHPUT
        ld hl,s_sector
        call puts
        ld hl,(cursec)
        call put_num
        ld a,'/'
        call CHPUT
        ld hl,(arg1)
        ld de,(arg2)
        add hl,de
        call put_num
        ld a,' '
        jp CHPUT

; ---- FDD の 0 セクタを BUF に読む (Z = 成功)
read_boot:
        ld de,BUF
        ld c,F_SETDTA
        call BDOS
        ld b,TRIES
.try:   push bc
        call disk_prep
        ld de,0
        ld a,(fdd)
        ld l,a
        ld h,1
        ld c,F_RDABS
        call BDOS
        call disk_check
        pop bc
        ret z
        djnz .try
        ld hl,0
        ld (cursec),hl
        or 1
        ret

; ディスクエラーの印を消す
disk_prep:
        xor a
        ld (errflag),a
        ret

; BDOS の戻り値 A とディスクエラーの印から成否 (Z = 成功)
disk_check:
        or a
        jr z,.ok
        ld (errcode),a
        ret
.ok:    ld a,(errflag)
        or a
        ret

; ディスクエラーのとき Disk BASIC から呼ばれる (C = エラーの種類)。
; 印を付けて「無視」で戻り、呼び出し側で判定する
disk_error:
        ld a,c
        ld (errcode),a
        ld a,1
        ld (errflag),a
        ld c,0
        ret
diskve_ptr:
        dw disk_error

; ---------------------------------------------------------------------------
; DCPY.REQ を読んで seq / cmd / arg1..3 に入れる (Z = 読めた)
read_req:
        ld hl,fn_req
        call fcb_open
        ret nz
        ld hl,1
        ld (fcb + 0Eh),hl
        ld de,reqbuf
        ld c,F_SETDTA
        call BDOS
        ld hl,63
        ld de,fcb
        ld c,F_RDBLK
        call BDOS               ; HL = 読めたバイト数
        ld de,reqbuf
        add hl,de
        ld (hl),0
        call fcb_close
        ; "FDDLINK "
        ld hl,reqbuf
        ld de,c_magic
.m:     ld a,(de)
        or a
        jr z,.mok
        cp (hl)
        ret nz
        inc hl
        inc de
        jr .m
.mok:   call parse_num
        ld (seq),de
        ; 命令の単語
        call skip_sp
        ld de,cmd
        ld b,7
.c:     ld a,(hl)
        cp '!'
        jr c,.cend
        ld (de),a
        inc hl
        inc de
        djnz .c
.cend:  xor a
        ld (de),a
        call parse_num          ; WRITE / READ では k (使わない)、FORMAT では n
        ld (arg0),de
        call parse_num
        ld (arg1),de
        call parse_num
        ld (arg2),de
        call parse_num
        ld (arg3),de
        xor a
        ret

skip_sp:
        ld a,(hl)
        cp ' '
        ret nz
        inc hl
        jr skip_sp

; HL の 10 進数を DE に (なければ 0)
parse_num:
        call skip_sp
        ld de,0
.d:     ld a,(hl)
        sub '0'
        ret c
        cp 10
        ret nc
        inc hl
        push hl
        ld h,d
        ld l,e
        add hl,hl
        add hl,hl
        add hl,de
        add hl,hl               ; DE * 10
        ld e,a
        ld d,0
        add hl,de
        ex de,hl
        pop hl
        jr .d

; HL と DE の文字列 (0 終わり) が同じなら Z
streq:  ld a,(de)
        cp (hl)
        ret nz
        or a
        ret z
        inc hl
        inc de
        jr streq

; ---------------------------------------------------------------------------
; DCPY.STS を書く
sts_begin:
        ld hl,stsbuf
        ld (stsp),hl
        ld hl,c_magic
        call app_str
        ld hl,(lastseq)
        call app_num
        ld a,' '
        jp app_chr

sts_end:
        ld a,13
        call app_chr
        ld a,10
        call app_chr
        ld hl,fn_sts
        call fcb_create
        ret nz
        ld hl,1
        ld (fcb + 0Eh),hl
        ld de,stsbuf
        ld c,F_SETDTA
        call BDOS
        ld hl,(stsp)
        ld de,stsbuf
        or a
        sbc hl,de
        ld de,fcb
        ld c,F_WRBLK
        call BDOS
        call fcb_close
        ; BUF を DTA に戻しておく
        ld de,BUF
        ld c,F_SETDTA
        jp BDOS

sts_done:
        call sts_begin
        ld hl,s_r_done
        call app_str
        call sts_end
        ld hl,s_done
        jp puts

sts_abort:
        call sts_begin
        ld hl,s_r_abort
        call app_str
        call sts_end
        ld hl,s_aborted
        jp puts

; "ERR <理由>" (HL = 理由)
sts_err0:
        push hl
        call sts_begin
        ld hl,s_r_err
        call app_str
        pop hl
        push hl
        call app_str
        call sts_end
        pop hl
        jr show_err

; "ERR <理由> <セクタ> <エラーコード>"
sts_err_read:
        ld hl,s_e_read
sts_err_sec:
        push hl
        call sts_begin
        ld hl,s_r_err
        call app_str
        pop hl
        push hl
        call app_str
        ld a,' '
        call app_chr
        ld hl,(cursec)
        call app_num
        ld a,' '
        call app_chr
        ld a,(errcode)
        ld l,a
        ld h,0
        call app_num
        call sts_end
        pop hl
show_err:
        push hl
        ld hl,s_error
        call puts
        pop hl
        call puts
        ld hl,s_crlf
        jp puts

app_str:
        ld a,(hl)
        or a
        ret z
        call app_chr
        inc hl
        jr app_str

app_chr:
        push hl
        ld hl,(stsp)
        ld (hl),a
        inc hl
        ld (stsp),hl
        pop hl
        ret

app_num:
        call num_str
        ld hl,numbuf
        jr app_str

put_num:
        call num_str
        ld hl,numbuf
        jp puts

; HL を 10 進文字列にして numbuf へ
num_str:
        ld de,numbuf
        ld b,0                  ; 先頭の 0 を出したか
        ld ix,pow10
.p:     ld c,(ix + 0)
        ld a,(ix + 1)
        or c
        jr z,.last
        push de
        ld e,c
        ld d,(ix + 1)
        xor a
.s:     or a
        sbc hl,de
        jr c,.u
        inc a
        jr .s
.u:     add hl,de
        pop de
        or a
        jr nz,.put
        bit 0,b
        jr z,.nx
.put:   add a,'0'
        ld (de),a
        inc de
        ld b,1
.nx:    inc ix
        inc ix
        jr .p
.last:  ld a,l
        add a,'0'
        ld (de),a
        inc de
        xor a
        ld (de),a
        ret
pow10:  dw 10000, 1000, 100, 10, 0

; ---------------------------------------------------------------------------
; FCB (HL = 11 文字の名前)。ドライブ 0 = 今のドライブ (ESERAMair)
fcb_init:
        push hl
        ld hl,fcb
        ld b,37
.z:     ld (hl),0
        inc hl
        djnz .z
        pop hl
        ld de,fcb + 1
        ld bc,11
        ldir
        ret

fcb_open:
        call fcb_init
        ld de,fcb
        ld c,F_OPEN
        call BDOS
        jr fcb_rr0

fcb_create:
        call fcb_init
        ld de,fcb
        ld c,F_CREATE
        call BDOS
fcb_rr0:
        push af
        ld hl,0
        ld (fcb + 21h),hl
        ld (fcb + 23h),hl
        pop af
        or a
        ret

fcb_close:
        ld de,fcb
        ld c,F_CLOSE
        jp BDOS

; ---------------------------------------------------------------------------
; FDD を探す: Nextor ではない (MSX-DOS の) ドライバのドライブ。A = 0..7 / 見つからなければ FFh
find_fdd:
        xor a
.d:     ld (letter),a
        ld hl,gbuf
        ld c,_GDLI
        call BDOS
        or a
        jr nz,.none             ; Nextor がない
        ld a,(gbuf + 0)
        cp 1
        jr nz,.n
        ld a,(gbuf + 1)
        ld (fdd_slot),a
        ld d,a
        ld a,(gbuf + 3)
        ld (fdd_rel),a          ; ドライバの中でのドライブ番号
        ld a,(gbuf + 2)
        ld e,a
        xor a
        ld hl,gbuf
        ld c,_GDRVR
        call BDOS
        or a
        jr nz,.n
        ld a,(gbuf + 4)
        bit 7,a
        jr nz,.n
        ld a,(letter)
        ret
.n:     ld a,(letter)
        inc a
        cp 8
        jr c,.d
.none:  ld a,0FFh
        ret

; ESC が押されたら Z (ほかのキーは捨てる)
esc_pressed:
        push bc
        call CHSNS
        jr z,.no
        call CHGET
        cp 27
        jr z,.yes
.no:    or 1
.yes:   pop bc
        ret

puts:   ld a,(hl)
        or a
        ret z
        call CHPUT
        inc hl
        jr puts

; ---------------------------------------------------------------------------
fn_req:     db "DCPY    REQ"
fn_sts:     db "DCPY    STS"
fn_dat:     db "DCPY    DAT"
c_magic:    db "FDDLINK ", 0
c_write:    db "WRITE", 0
c_read:     db "READ", 0
c_info:     db "INFO", 0
c_format:   db "FORMAT", 0
c_ping:     db "PING", 0
c_quit:     db "QUIT", 0
s_r_ready:  db "READY", 0
s_r_choices: db "CHOICES ", 0
s_r_fmtfail: db "ERR FMTFAIL ", 0
s_e_choice: db "CHOICE", 0
s_r_done:   db "DONE", 0
s_r_abort:  db "ABORT", 0
s_r_err:    db "ERR ", 0
s_r_info:   db "INFO ", 0
s_r_format: db "ERR FORMAT ", 0
s_r_confirm: db "BUSY CONFIRM", 0
s_e_cmd:    db "COMMAND", 0
s_e_nodata: db "NODATA", 0
s_e_short:  db "SHORT", 0
s_e_write:  db "WRITE", 0
s_e_read:   db "READ", 0
s_e_create: db "CREATE", 0
s_e_full:   db "FULL", 0

; 半角カナは build.ps1 が MSX の文字コード (Shift_JIS の 1 バイト文字と同じ) に変換する
s_title:    db 12, "ERA Launcher FDD ﾘﾝｸ  (DSK <-> FDD)", 13, 10, 13, 10, 0
s_nofdd:    db "FDD ｶﾞ ﾐﾂｶﾘﾏｾﾝ (Nextor ｶﾞ ﾋﾂﾖｳﾃﾞｽ)", 13, 10
            db "ﾅﾆｶ ｷｰｦ ｵｽﾄ ﾓﾄﾞﾘﾏｽ", 13, 10, 0
s_fdd:      db "FDD: ", 0
s_air:      db ":   ESERAMair: ", 0
s_colon:    db ":", 13, 10, 0
s_wait:     db 13, 10, "PC ｶﾗﾉ ｲﾗｲｦ ﾏｯﾃｲﾏｽ  (ESC: ｼｭｳﾘｮｳ)", 13, 10, 0
s_info:     db "FDD ｦ ｼﾗﾍﾞﾃｲﾏｽ", 13, 10, 0
s_confirm1: db 13, 10, "DSK ｦ FDD ", 0
s_confirm2: db ": ﾆ ｶｷｺﾐﾏｽ", 13, 10
            db "FDD ﾉ ﾅｶﾐﾊ ｷｴﾏｽ", 13, 10
            db "RET: ｶｷｺﾑ   ESC: ﾁｭｳｼ", 13, 10, 0
s_writing:  db "FDD ﾆ ｶｷｺﾝﾃﾞｲﾏｽ", 13, 10, 0
s_reading:  db "FDD ｶﾗ ﾖﾐﾄｯﾃｲﾏｽ", 13, 10, 0
s_sector:   db "sector ", 0
s_done:     db 13, 10, "ｵﾜﾘﾏｼﾀ", 13, 10, 0
s_aborted:  db 13, 10, "ﾁｭｳｼｼﾏｼﾀ", 13, 10, 0
s_badfmt:   db "FDD ﾉ ﾌｫｰﾏｯﾄｶﾞ DSK ﾄ ﾁｶﾞｲﾏｽ", 13, 10, 0
s_fconfirm1: db 13, 10, "FDD ", 0
s_fconfirm2: db ": ｦ ﾌｫｰﾏｯﾄ ｼﾏｽ", 13, 10
            db "FDD ﾉ ﾅｶﾐﾊ ｽﾍﾞﾃ ｷｴﾏｽ", 13, 10
            db "RET: ﾌｫｰﾏｯﾄ   ESC: ﾁｭｳｼ", 13, 10, 0
s_choices:  db "ﾌｫｰﾏｯﾄﾉ ｼｭﾙｲｦ ｼﾗﾍﾞﾃｲﾏｽ", 13, 10, 0
s_formatting: db "ﾌｫｰﾏｯﾄ ｼﾃｲﾏｽ  (1ﾌﾟﾝ ﾎﾄﾞ)", 13, 10, 0
s_fmtfail:  db "ﾌｫｰﾏｯﾄ ﾃﾞｷﾏｾﾝﾃﾞｼﾀ", 0
s_error:    db 13, 10, "ｴﾗｰ: ", 0
s_crlf:     db 13, 10, 0

last:
        outend

save_sp:    dw 0
old_diskve: dw 0
seq:        dw 0
lastseq:    dw 0
arg0:       dw 0
arg1:       dw 0
arg2:       dw 0
arg3:       dw 0
cursec:     dw 0
left:       dw 0
stsp:       dw 0
curdrv:     db 0
fdd:        db 0
letter:     db 0
fdd_slot:   db 0
fdd_rel:    db 0
fmtsel:     db 0
fmtnx:      db 0
nsec:       db 0
errflag:    db 0
errcode:    db 0
cmd:        ds 8
numbuf:     ds 8
reqbuf:     ds 64
stsbuf:     ds 256
gbuf:       ds 64
fcb:        ds 37
            assert $ < 0DE00h, "work area too close to Disk BASIC HIMEM"
