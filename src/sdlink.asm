; ===========================================================================
;  SDLINK.BIN  -  ERA Launcher SD リンク (SD Mapper の SD カードを PC から読み書きする)
;
;  ESERAMair (FW v1.4 から) の TCP/IP UNAPI で TCP の待ち受けをし、PC (ERALauncher.exe の
;  「SD カード」タブ) からの依頼で SD カードの一覧・書き込み・削除をする。ESERAMair のディスクは通らない。
;  ファイルは MSX-DOS2 の呼び出し (BDOS F37Dh) で扱う (SD Mapper を挿すと Nextor は DOS2 で動く)。
;
;  PC -> MSX (1 行ずつ、CR LF)               MSX -> PC
;    HELLO                                     SDLINK 1 <ドライブ>: <空き KB> <全体 KB>
;    LIST <フォルダ>                           D <名前> / F <名前> <大きさ> ... 最後に "."
;    PUT <パス> <大きさ>                       GO -> (PC が中身をそのまま送る) -> OK
;    DEL <パス> / MKDIR <パス> / RMDIR <パス>  OK
;    FRAG <パス>                               OK <かたまりの数> (1 = ひと続き。CALL MAPDRV で重ねられる)
;    DEFRAG <パス>                             OK 1 (MSX の中でひと続きの場所にコピーし直す)。だめなら ERR FRAG
;    QUIT                                      BYE (BASIC に戻る -> 起動ファイルがランチャーに戻す)
;    失敗したときは "ERR <理由>" (DOS のエラーは 16 進 2 桁)
;  パスは SD カードのドライブ ("B:\GAMES\X.BIN" など) だけ受け付ける (ESERAMair や FDD には書かない)。
;  書き込みが途中で切れたファイルは消す。MSX で ESC を押すと終わる。PC からの QUIT (AIRDESK.REQ) にも答える。
;
;  起動 (ランチャーの隠れたアプリ):  CLEAR 200,&H8FFF : BLOAD "SDLINK.BIN",R
;  メモリは 9000h-D5FFh だけ使う (SD Mapper を挿すとメモリの上限が D811h まで下がるため)。
; ===========================================================================

CHSNS       equ 009Ch
CHGET       equ 009Fh
CHPUT       equ 00A2h
INITXT      equ 006Ch
POSIT       equ 00C6h
ERAFNK      equ 00CCh
CALSLT      equ 001Ch
LINL40      equ 0F3AEh
HOKVLD      equ 0FB20h
EXTBIO      equ 0FFCAh
ARG         equ 0F847h
BDOS        equ 0F37Dh

_CURDRV     equ 19h
_ALLOC      equ 1Bh
_FFIRST     equ 40h
_FNEXT      equ 41h
_CREATE     equ 44h
_CLOSE      equ 45h
_WRITE      equ 49h
_DELETE     equ 4Dh
_OPEN       equ 43h
_READ       equ 48h
_RENAME     equ 4Eh
_GETCLUS    equ 7Eh         ; Nextor: クラスタの情報 (+8 = FAT の値、+11 bit3 = 最後、bit4 = 空き)
NTMP        equ 8           ; DEFRAG でコピーし直す回数の上限
_DOSVER     equ 6Fh
_GDLI       equ 79h

T_IPINFO    equ 2
T_OPEN      equ 13
T_CLOSE     equ 14
T_ABORT     equ 15
T_STATE     equ 16
T_SEND      equ 17
T_RCV       equ 18
T_WAIT      equ 29
ERR_BUFFER  equ 13

PORT        equ 8001
RXSZ        equ 512
DSZ         equ 8192        
LINEMAX     equ 120
OBUFSZ      equ 160         ; 返事 1 行の場所 (CR LF こみ)
LOGN        equ 14          ; ログの行数 (8 行目から)
LOGW        equ 40          ; 1 行の場所 (39 文字 + 0)
TIMEOUT     equ 1800        ; 書き込み中、これだけのフレーム (約 30 秒) データが来なければやめる

        output "build/SDLINK.BIN"
        org 9000h - 7
        db 0FEh
        dw start, last - 1, start

start:
        ld (savesp),sp
        ei
        call aq_init            ; 起動したときに残っていた AIRDESK.REQ を覚えておく
        xor a
        ld (conn),a
        ld (online),a
        ld (linelen),a
        ld hl,0
        ld (rxn),hl
        call log_clear
        call scr_init
        ; ---- MSX-DOS2 で動いているか
        ld c,_DOSVER
        call BDOS
        ld a,b
        cp 2
        ld hl,s_e_dos1
        jp c,fatal
        ld c,_CURDRV
        call BDOS
        ld (curdrv),a
        ; ---- SD カードのドライブ
        call find_sd
        ld hl,s_e_nosd
        jp c,fatal
        ; ---- TCP/IP UNAPI
        call find_tcp
        ld hl,s_e_notcp
        jp c,fatal
        call get_ip
        call get_free
        ld a,1
        ld (freeok),a
        call draw_head
        ; ---- 待ち受け
        ld b,0
        ld a,T_ABORT            ; 前に残っていた接続をすべて捨てる
        call tcall
        call tcp_listen
        jr nc,.lsok
        ; 断られた: 前の接続の後片付け (TCP の TIME_WAIT) が ESERAMair に残っているかもしれないので、
        ;  1 秒ごとに 3 分までやり直す (ESC でやめる)
        ld hl,s_lwait
        call set_msg
        ld hl,180
        ld (idlecnt),hl
.lsr:   ld b,60
.lsw:   push bc
        call chk_esc
        pop bc
        jp c,quit
        push bc
        call idle
        pop bc
        djnz .lsw
        call tcp_listen
        jr nc,.lsok
        ld hl,(idlecnt)
        dec hl
        ld (idlecnt),hl
        ld a,h
        or l
        jr nz,.lsr
        ld hl,s_e_listen
        jp fatal
.lsok:  ld hl,s_wait
        call set_msg

; ---------------------------------------------------------------- いつもの流れ
main:
        call chk_esc
        jp c,quit
        ld a,(conn)
        ld b,a
        ld hl,0
        ld a,T_STATE
        call tcall
        or a
        jr nz,.reopen
        ld a,b
        cp 4                    ; ESTABLISHED
        jr z,.est
        cp 4
        jr nc,.closed           ; 5-10 (CLOSE-WAIT など): PC が切った
        ; LISTEN / SYN: PC を待つ
        call went_off
        call idle
        jr main
.est:   ld a,(online)
        or a
        call z,went_on
        call serve
        jr main
.closed:
        call went_off
        ld a,(conn)
        ld b,a
        ld a,T_ABORT
        call tcall
.reopen:
        call tcp_listen
        jr nc,main
        call idle
        jr main

; 1 フレーム待ち、PC からの QUIT (AIRDESK.REQ) を見る
idle:
        ei
        halt
        ld a,T_WAIT
        call tcall
        call aq_tick
        ret nc
        jp quit

; PC がつながった・切れた
went_on:
        ld a,1
        ld (online),a
        xor a
        ld (linelen),a
        ld hl,0
        ld (rxn),hl
        ld hl,s_conn
        jp set_msg
went_off:
        ld a,(online)
        or a
        ret z
        xor a
        ld (online),a
        ld hl,s_wait
        jp set_msg

; ESC が押されたら Cy=1
chk_esc:
        call CHSNS
        jr nz,.k
        xor a                   ; Cy=0 (CHSNS は Cy を決めない)
        ret
.k:     call CHGET
        cp 1Bh
        scf
        ret z
        or a
        ret

; ---------------------------------------------------------------- 終わる
quit:
        call sdc_save
        ld a,(conn)
        or a
        jr z,.q
        ld b,a
        ld a,T_ABORT
        call tcall
.q:     ld sp,(savesp)
        ret

; 終わるとき、SD カードのドライブと空き・全体 (MB) を A:\AIRDESK.SDC に書く ("B: 3123 3776")。
;  ランチャーが 6 行目に出す (ランチャーで数えると数秒かかるため)
sdc_save:
        ld a,(freeok)
        or a
        ret z
        call lb_start
        ld a,(sddrv)
        add a,'A'
        call lb_chr
        ld a,':'
        call lb_chr
        ld a,' '
        call lb_chr
        ld hl,freekb
        call lb_mbn
        ld a,' '
        call lb_chr
        ld hl,totkb
        call lb_mbn
        ld a,13
        call lb_chr
        ld a,10
        call lb_chr
        call aq_flush
        ld de,s_sdcfile
        xor a
        ld b,0
        ld c,_CREATE
        call BDOS
        or a
        ret nz
        ld a,b
        ld (fh),a
        ld hl,(lbp)
        ld de,tline
        or a
        sbc hl,de
        ld a,(fh)
        ld b,a
        ld c,_WRITE
        call BDOS
        ld a,(fh)
        ld b,a
        ld c,_CLOSE
        call BDOS
        jp aq_flush

; 続けられないとき: HL = 理由。キーか PC からの QUIT で終わる
fatal:
        call set_msg
        ld hl,s_anykey
        ld de,0107h
        call print_at
.w:     ei
        halt
        call CHSNS
        jr nz,.k
        call aq_tick
        jr nc,.w
        jp quit
.k:     call CHGET
        jp quit

; ---------------------------------------------------------------- 依頼を受け取る
serve:
.l:     call getc
        jr c,.none
        cp 0Ah
        jr z,.eol
        cp 0Dh
        jr z,.l
        ld c,a
        ld a,(linelen)
        cp LINEMAX
        jr nc,.l                ; 長すぎる行は切り捨てる
        ld e,a
        ld d,0
        ld hl,linebuf
        add hl,de
        ld (hl),c
        inc a
        ld (linelen),a
        jr .l
.eol:   ld a,(linelen)
        ld e,a
        ld d,0
        ld hl,linebuf
        add hl,de
        ld (hl),0
        xor a
        ld (linelen),a
        jp do_cmd
.none:  ld a,T_WAIT
        jp tcall

; 受け取ったデータから 1 バイト -> A (Cy=1: いまは何もない)
getc:
        ld hl,(rxn)
        ld a,h
        or l
        jr nz,.have
        ld a,(conn)
        ld b,a
        ld de,rxbuf
        ld hl,RXSZ
        ld a,T_RCV
        call tcall
        or a
        scf
        ret nz
        ld a,b
        or c
        scf
        ret z
        ld (rxn),bc
        ld hl,rxbuf
        ld (rxp),hl
.have:  ld hl,(rxn)
        dec hl
        ld (rxn),hl
        ld hl,(rxp)
        ld a,(hl)
        inc hl
        ld (rxp),hl
        or a                    ; Cy=0
        ret

; linebuf の依頼を実行する
do_cmd:
        ; 最初の空白で命令と引数に分ける
        ld hl,linebuf
.sp:    ld a,(hl)
        or a
        jr z,.nosp
        cp ' '
        jr z,.cut
        inc hl
        jr .sp
.cut:   ld (hl),0
        inc hl
.nosp:  ld (argp),hl
        ld hl,cmdtab
.t:     ld e,(hl)
        inc hl
        ld d,(hl)
        inc hl
        ld a,d
        or e
        jr z,.unk
        push hl
        ld hl,linebuf
        call strcmp             ; HL と DE が同じなら Z
        pop hl
        jr z,.go
        inc hl
        inc hl
        jr .t
.go:    ld e,(hl)
        inc hl
        ld d,(hl)
        ex de,hl
        jp (hl)
.unk:   ld hl,s_r_cmd
        jp reply

cmdtab: dw s_c_hello, c_hello
        dw s_c_list, c_list
        dw s_c_put, c_put
        dw s_c_del, c_del
        dw s_c_mkdir, c_mkdir
        dw s_c_rmdir, c_rmdir
        dw s_c_frag, c_frag
        dw s_c_defrag, c_defrag
        dw s_c_quit, c_quit
        dw 0

; ---- HELLO -> "SDLINK 1 B: <空き KB> <全体 KB>"
c_hello:
        call draw_head
        call lb_start
        ld hl,s_r_hello
        call lb_str
        ld a,(sddrv)
        add a,'A'
        call lb_chr
        ld a,':'
        call lb_chr
        ld a,' '
        call lb_chr
        ld hl,freekb
        call lb_u32
        ld a,' '
        call lb_chr
        ld hl,totkb
        call lb_u32
        ld hl,tline
        jp reply

; ---- QUIT -> "BYE" と答えて終わる
c_quit:
        ld hl,s_r_bye
        call reply
        ; PC が先に切るのを待ってから切る (先に切った側に後片付け (TIME_WAIT) が残る。
        ;  ESERAMair に残ると、すぐ次に起動したとき待ち受けを断られる)
        ld hl,120
        ld (idlecnt),hl
.pw:    ei
        halt
        ld a,T_WAIT
        call tcall
        ld a,(conn)
        ld b,a
        ld hl,0
        ld a,T_STATE
        call tcall
        or a
        jr nz,.cl               ; もうない
        ld a,b
        cp 4
        jr nz,.cl               ; PC が切った (CLOSE-WAIT)
        ld hl,(idlecnt)
        dec hl
        ld (idlecnt),hl
        ld a,h
        or l
        jr nz,.pw
.cl:    ld a,(conn)
        ld b,a
        ld a,T_CLOSE
        call tcall
        ld b,30                 ; 閉じ終わるまで少し待つ
.w:     push bc
        ei
        halt
        ld a,T_WAIT
        call tcall
        pop bc
        djnz .w
        jp quit

; ---- DEL <パス>
c_del:
        call path_ok
        ret c
        call old_size           ; 消す前の大きさ (tmp32。フォルダなら 0)
        ld de,(argp)
        ld c,_DELETE
        call BDOS
        or a
        jp nz,err_dos
        ld hl,s_l_del
        call log_path
        call free_add
        call draw_head
        jp reply_ok

; ---- MKDIR <パス>
c_mkdir:
        call path_ok
        ret c
        ld de,(argp)
        xor a
        ld b,10h                ; ディレクトリを作る
        ld c,_CREATE
        call BDOS
        or a
        jp nz,err_dos
        ld hl,s_l_mkdir
        call log_path
        jp reply_ok

; ---- RMDIR <パス> (空のフォルダだけ消せる)
c_rmdir:
        jp c_del

; ---- FRAG <パス> -> "OK <かたまりの数>"
c_frag:
        call path_ok
        ret c
        ld de,(argp)
        call count_ext
        jp c,err_dos
        jp reply_okn

; ---- DEFRAG <パス> -> ひと続きになるまでコピーし直して "OK 1"
;  コピーがまたとびとびなら、それを残して (隙間をふさいだまま) もう一度コピーする。
;  ひと続きのコピーができたら、元を消してコピーを元の名前に変え、途中のコピーを消す。
c_defrag:
        call path_ok
        ret c
        ld de,(argp)
        call count_ext
        jp c,err_dos
        ld a,h
        or a
        jr nz,.need
        ld a,l
        cp 2
        jp c,reply_okn          ; もうひと続き
.need:  call split_path
        ld hl,(tmpend)
        ld de,patbuf + LINEMAX - 12
        or a
        sbc hl,de
        jr c,.lenok
        ld hl,s_r_param         ; パスが長すぎて、コピーの名前が入らない
        jp reply
.lenok: ld hl,s_l_defrag
        call log_path
        xor a
        ld (tmpi),a
.try:   ld a,(tmpi)
        call make_tmp
        call copy_file
        jr c,.fail
        ld de,patbuf
        call count_ext
        jr c,.fail
        ld a,h
        or a
        jr nz,.again
        dec l
        jr z,.ok
.again: ld a,(tmpi)
        inc a
        ld (tmpi),a
        cp NTMP
        jr c,.try
        call del_tmps
        ld hl,s_l_dfail
        call log_path
        ld hl,s_r_frag
        jp reply
.fail:  push af
        ld hl,tmpi              ; 今のコピーも消す
        inc (hl)
        call del_tmps
        ld hl,s_l_dfail
        call log_path
        call draw_head
        pop af
        jp err_dos
.ok:    ld de,(argp)            ; 元を消して
        ld c,_DELETE
        call BDOS
        or a
        jr nz,.fail
        ld de,patbuf            ; コピーを元の名前に
        ld hl,(namep)
        ld c,_RENAME
        call BDOS
        or a
        jp nz,err_dos           ; (起きないはず。コピーは SDLTMPn.TMP として残る)
        call del_tmps
        ld hl,s_l_dfok
        call log_path
        call draw_head
        ld hl,1

; "OK <HL>" と答える
reply_okn:
        ld (tmp32),hl
        ld hl,0
        ld (tmp32 + 2),hl
        call lb_start
        ld hl,s_r_ok
        call lb_str
        ld a,' '
        call lb_chr
        ld hl,tmp32
        call lb_u32
        ld hl,tline
        jp reply

; DE のファイルが SD カードの中で何かたまりに分かれているか (HL = 数。Cy=1: A = DOS のエラー)
count_ext:
        ld b,0
        ld ix,fib
        ld c,_FFIRST
        call BDOS
        or a
        scf
        ret nz
        ld hl,1
        ld (extn),hl
        ld hl,0
        ld (iter),hl
        ld de,(fib + 19)        ; 最初のクラスタ (0 = 空のファイル)
        ld a,d
        or e
        jr z,.done
.lp:    ld (clus),de
        ld hl,(iter)            ; つながりが輪になっていても止まる
        inc hl
        ld (iter),hl
        ld a,h
        or l
        ld a,0B0h               ; .ICLUS
        scf
        ret z
        ld a,(sddrv)
        inc a
        ld hl,gbuf
        ld c,_GETCLUS
        call BDOS
        or a
        scf
        ret nz
        ld a,(gbuf + 11)
        and 18h                 ; 最後 / 空き
        jr nz,.done
        ld de,(gbuf + 8)        ; 次のクラスタ
        ld hl,(clus)
        inc hl
        or a
        sbc hl,de
        jr z,.lp
        ld hl,(extn)
        inc hl
        ld (extn),hl
        jr .lp
.done:  ld hl,(extn)
        or a
        ret

; argp のパスを分ける: patbuf = フォルダまで ("B:\GAMES\")、tmpend = その後ろ、namep = argp の名前の位置
split_path:
        ld hl,(argp)
        inc hl
        inc hl
        ld (namep),hl           ; "\" がなければ "B:" の後ろ
        ld hl,patbuf + 2
        ld (tmpend),hl
        ld hl,(argp)
        ld de,patbuf
.lp:    ld a,(hl)
        or a
        ret z
        ld (de),a
        inc hl
        inc de
        cp '\'
        jr nz,.lp
        ld (namep),hl
        ld (tmpend),de
        jr .lp

; patbuf の後ろに "SDLTMP<A>.TMP" を付ける
make_tmp:
        ld de,(tmpend)
        ld hl,s_tmpn
        ld bc,6
        ldir
        add a,'0'
        ld (de),a
        inc de
        ld hl,s_tmpx
        ld bc,5
        ldir
        ret

; SDLTMP0 .. SDLTMP<tmpi - 1> を消す
del_tmps:
        ld a,(tmpi)
        or a
        ret z
        ld b,a
.lp:    push bc
        ld a,b
        dec a
        call make_tmp
        ld de,patbuf
        ld c,_DELETE
        call BDOS
        pop bc
        djnz .lp
        ret

; argp のファイルを patbuf の名前にコピーする (Cy=1: A = DOS のエラー)
copy_file:
        ld de,(argp)
        ld a,1                  ; 読むだけ
        ld c,_OPEN
        call BDOS
        or a
        scf
        ret nz
        ld a,b
        ld (fh),a
        ld de,patbuf
        xor a
        ld b,0
        ld c,_CREATE
        call BDOS
        or a
        jr nz,.e1
        ld a,b
        ld (fh2),a
        ld hl,0
        ld (cpkb),hl
.lp:    ld a,(fh)
        ld b,a
        ld de,dbuf
        ld hl,DSZ
        ld c,_READ
        call BDOS
        cp 0C7h                 ; .EOF
        jr z,.end
        or a
        jr nz,.e2
        ld a,h
        or l
        jr z,.end
        push hl
        ld a,(fh2)
        ld b,a
        ld de,dbuf
        ld c,_WRITE
        call BDOS
        pop de
        or a
        jr nz,.e2
        or a
        sbc hl,de
        ld a,0D4h               ; .DKFUL: 全部は書けなかった
        jr nz,.e2
        ld hl,(cpkb)
        ld de,DSZ / 1024
        add hl,de
        ld (cpkb),hl
        call df_progress
        jr .lp
.end:   call .close2
        call .close1
        or a
        ret
.e2:    push af
        call .close2
        pop af
.e1:    push af
        call .close1
        pop af
        scf
        ret
.close1:
        ld a,(fh)
        ld b,a
        ld c,_CLOSE
        jp BDOS
.close2:
        ld a,(fh2)
        ld b,a
        ld c,_CLOSE
        jp BDOS

; DEFRAG の進み具合を、ログの最後の行に "ﾃﾞﾌﾗｸﾞ <パス> <KB>KB"
df_progress:
        ld hl,(cpkb)
        ld (tmp32),hl
        ld hl,0
        ld (tmp32 + 2),hl
        call lb_start
        ld hl,s_l_defrag
        call lb_str
        ld hl,(argp)
        call lb_str
        ld a,' '
        call lb_chr
        ld hl,tmp32
        call lb_u32
        ld hl,s_kb
        call lb_str
        ld hl,tline
        jp log_last

; ---- LIST <フォルダ>
c_list:
        call path_ok
        ret c
        ; patbuf = フォルダ + "\" + "*.*"
        ld hl,(argp)
        ld de,patbuf
        ld b,LINEMAX - 5
.cp:    ld a,(hl)
        or a
        jr z,.ce
        ld (de),a
        inc hl
        inc de
        djnz .cp
.ce:    dec de
        ld a,(de)
        inc de
        cp '\'
        jr z,.cs
        ld a,'\'
        ld (de),a
        inc de
.cs:    ld hl,s_star
        ld bc,4
        ldir
        ld de,patbuf
        ld b,10h                ; フォルダも
        ld ix,fib
        ld c,_FFIRST
        call BDOS
.e:     or a
        jr z,.ent
        cp 0D7h                 ; .NOFIL: もうない
        jp nz,err_dos
        ld hl,s_r_end
        jp reply
.ent:   ld a,(fib + 1)
        cp '.'
        jr z,.next              ; "." と ".."
        call lb_start
        ld a,(fib + 14)
        and 10h
        ld a,'D'
        jr nz,.d
        ld a,'F'
.d:     push af
        call lb_chr
        ld a,' '
        call lb_chr
        ld hl,fib + 1
        call lb_str
        pop af
        cp 'F'
        jr nz,.s
        ld a,' '
        call lb_chr
        ld hl,fib + 21
        call lb_u32
.s:     ld hl,tline
        call reply
.next:  ld ix,fib
        ld c,_FNEXT
        call BDOS
        jr .e

; ---- PUT <パス> <大きさ>
c_put:
        ; 大きさを切り分ける
        ld hl,(argp)
.f:     ld a,(hl)
        or a
        jp z,.bad
        cp ' '
        jr z,.g
        inc hl
        jr .f
.g:     ld (hl),0
        inc hl
        call parse_u32          ; -> putrem
        jp c,.bad
        call path_ok
        ret c
        ld hl,putrem
        ld de,puttot
        ld bc,4
        ldir
        call old_size           ; 上書きするなら、前のファイルのぶん空きが戻る
        call free_add
        ld de,(argp)
        xor a
        ld b,0
        ld c,_CREATE
        call BDOS
        or a
        jp nz,err_dos
        ld a,b
        ld (fh),a
        ld hl,s_l_put
        call log_path
        ld hl,s_r_go
        call reply
        ld hl,0
        ld (dfill),hl
        ld (idlecnt),hl
.lp:    ld hl,putrem
        call is_zero32
        jp z,.last
        ; 今回受け取れる最大 = min(残り, DSZ - dfill)
        ld hl,DSZ
        ld de,(dfill)
        or a
        sbc hl,de
        ld a,(putrem + 2)
        ld c,a
        ld a,(putrem + 3)
        or c
        jr nz,.cap              ; 残りが 64KB 以上
        ld de,(putrem)
        push hl
        or a
        sbc hl,de
        pop hl
        jr c,.cap
        ex de,hl                ; 残りのほうが小さい
.cap:   ld (want),hl
        ld hl,(dfill)
        ld de,dbuf
        add hl,de
        ex de,hl                ; DE = 書き込む先
        ld hl,(rxn)
        ld a,h
        or l
        jr z,.rcv
        ; 先に受け取ってあるぶんから
        ld bc,(want)
        push hl
        or a
        sbc hl,bc
        pop hl
        jr nc,.mv
        ld b,h
        ld c,l
.mv:    push bc
        ld hl,(rxp)
        ldir
        ld (rxp),hl
        pop bc
        ld hl,(rxn)
        or a
        sbc hl,bc
        ld (rxn),hl
        jr .got
.rcv:   ld a,(conn)
        ld b,a
        ld hl,(want)
        ld a,T_RCV
        call tcall
        or a
        jp nz,.cut
        ld a,b
        or c
        jr nz,.got
        ; 来ていない
        call chk_esc
        jp c,.esc
        ld a,(conn)
        ld b,a
        ld hl,0
        ld a,T_STATE
        call tcall
        or a
        jp nz,.cut
        ld a,b
        cp 4
        jp nz,.cut              ; ESTABLISHED でなくなった (データは受け取りきっている)
        ei
        halt
        ld a,T_WAIT
        call tcall
        ld hl,(idlecnt)
        inc hl
        ld (idlecnt),hl
        ld de,TIMEOUT
        or a
        sbc hl,de
        jp nc,.cut
        jp .lp
.got:   ; BC = 受け取ったバイト数
        ld hl,0
        ld (idlecnt),hl
        ld hl,(dfill)
        add hl,bc
        ld (dfill),hl
        ld hl,putrem
        call sub32_bc
        ld hl,(dfill)
        ld de,DSZ
        or a
        sbc hl,de
        jp c,.lp                ; まだいっぱいでない
        call .flush
        jp nc,.lp
        jp .wfail
.last:  call .flush
        jp c,.wfail
        ld a,(fh)
        ld b,a
        ld c,_CLOSE
        call BDOS
        call put_progress
        ld hl,puttot
        call size_kb
        call free_sub
        call draw_head
        jp reply_ok
; dbuf の dfill バイトを書く (Cy=1: 失敗、A = エラー)
.flush: ld hl,(dfill)
        ld a,h
        or l
        ret z
        ld a,(fh)
        ld b,a
        ld de,dbuf
        ld c,_WRITE
        call BDOS
        or a
        scf
        ret nz
        ld de,(dfill)
        or a
        sbc hl,de
        ld a,0D4h               ; .DKFUL: 全部は書けなかった
        scf
        ret nz
        ld hl,0
        ld (dfill),hl
        call put_progress
        or a
        ret
.bad:   ld hl,s_r_param
        jp reply
.esc:   ld hl,s_e_esc
        call .abandon
        jp quit
.cut:   ld hl,s_l_cut           ; PC との接続が切れた・来なくなった
        call .abandon
        ld a,(conn)             ; 接続を捨てて、待ち受けからやり直す
        ld b,a
        ld a,T_ABORT
        call tcall
        ret
.wfail: push af                 ; 書けなかった: 返事をしてから接続を捨てる (PC はまだ送っているため)
        ld hl,s_l_wfail
        call .abandon
        pop af
        call err_dos
        ld a,(conn)
        ld b,a
        ld a,T_ABORT
        jp tcall
; 書きかけのファイルを閉じて消し、HL をログに出す
.abandon:
        push hl
        ld a,(fh)
        ld b,a
        ld c,_CLOSE
        call BDOS
        ld de,(argp)
        ld c,_DELETE
        call BDOS
        pop hl
        jp log_path

; 書き込みの進み具合を、ログの最後の行に "ｶｷｺﾐ <パス> <済んだ KB>KB"
put_progress:
        ld hl,puttot
        ld de,tmp32
        ld bc,4
        ldir
        ld hl,(putrem)          ; tmp32 = 全体 - 残り
        ld de,(tmp32)
        ex de,hl
        or a
        sbc hl,de
        ld (tmp32),hl
        ld hl,(putrem + 2)
        ld de,(tmp32 + 2)
        ex de,hl
        sbc hl,de
        ld (tmp32 + 2),hl
        ld b,10                 ; KB
.sh:    ld hl,tmp32 + 3
        srl (hl)
        dec hl
        rr (hl)
        dec hl
        rr (hl)
        dec hl
        rr (hl)
        djnz .sh
        call lb_start
        ld hl,s_l_put
        call lb_str
        ld hl,(argp)
        call lb_str
        ld a,' '
        call lb_chr
        ld hl,tmp32
        call lb_u32
        ld hl,s_kb
        call lb_str
        ld hl,tline
        jp log_last

; ---------------------------------------------------------------- 返事
reply_ok:
        ld hl,s_r_ok
; HL の文字列 + CR LF を PC に送る。1 回で送る (文字と改行を分けて送ると、2 回目が相手の
;  受け取りの知らせを待たされて、1 往復が数百ミリ秒延びる)
reply:
        ld de,obuf
        ld bc,0
.cp:    ld a,(hl)
        or a
        jr z,.end
        ld (de),a
        inc hl
        inc de
        inc c
        ld a,c
        cp OBUFSZ - 2
        jr c,.cp
.end:   ld a,0Dh
        ld (de),a
        inc de
        ld a,0Ah
        ld (de),a
        inc c
        inc c
        ld de,obuf
; DE から BC バイトを送る (出口がいっぱいなら待つ)
tsend:
        ld a,b
        or c
        ret z
.r:     push de
        push bc
        ld h,b
        ld l,c                  ; HL = 長さ
        ld a,(conn)
        ld b,a
        ld c,1                  ; PUSH
        ld a,T_SEND
        call tcall
        pop bc
        pop de
        cp ERR_BUFFER
        ret nz
        push de
        push bc
        ei
        ei
        halt
        ld a,T_WAIT
        call tcall
        pop bc
        pop de
        jr .r

; DOS のエラー A を "ERR xx" で返す
err_dos:
        push af
        call lb_start
        ld hl,s_r_err
        call lb_str
        pop af
        call lb_hex
        ld hl,tline
        jp reply

; 引数のパスが SD カードのドライブか (Cy=1: 違う。返事は済ませてある)
path_ok:
        ld hl,(argp)
        ld a,(hl)
        and 0DFh                ; 大文字に
        ld b,a
        ld a,(sddrv)
        add a,'A'
        cp b
        jr nz,.no
        inc hl
        ld a,(hl)
        cp ':'
        jr nz,.no
        or a
        ret
.no:    ld hl,s_r_drive
        call reply
        scf
        ret

; ---------------------------------------------------------------- TCP/IP UNAPI
; TCP/IP UNAPI を探す (Cy=1: ない・呼べない)
find_tcp:
        ld a,(HOKVLD)
        rrca
        jr nc,.no
        call .arg
        xor a
        ld b,a
        ld de,2222h
        call EXTBIO
        ld a,b
        or a
        jr z,.no
        call .arg
        ld a,1
        ld de,2222h
        call EXTBIO             ; -> A = スロット、B = セグメント (FFh = ROM)、HL = 入口
        ld (tslot),a
        ld (tent),hl
        ld a,h
        cp 0C0h
        jr nc,.ok               ; ページ 3: 直接呼ぶ
        ld a,b
        inc a
        jr nz,.no               ; マッパーの RAM にあるものは呼ばない
.ok:    or a
        ret
.no:    scf
        ret
.arg:   ld hl,s_tcpip
        ld de,ARG
        ld bc,7
        ldir
        ret

; UNAPI の呼び出し: A = 番号、B C DE HL = 入力 -> A B C DE HL = 出力
tcall:
        ld (tfn),a
        ld a,(tent + 1)
        cp 0C0h
        jr nc,.p3
        ld iy,(tslotw)
        ld ix,(tent)
        ld a,(tfn)
        call CALSLT
        ei
        ret
.p3:    ld a,(tfn)
        push hl
        ld hl,(tent)
        ex (sp),hl
        ret                     ; 入口へ (そこから呼んだところへ戻る)

; 待ち受けを開く (Cy=1: 失敗、A = エラー)
tcp_listen:
        ld hl,tparm
        ld a,T_OPEN
        call tcall
        or a
        scf
        ret nz
        ld a,b
        ld (conn),a
        or a
        ret

; ESERAMair の IP アドレス -> ipstr ("192.168.1.9"、わからなければ "?")
get_ip:
        ld hl,s_q
        ld de,ipstr
        ld bc,2
        ldir
        ld a,T_IPINFO
        ld b,1
        call tcall
        or a
        ret nz
        ld (tmp32),hl           ; L.H.E.D の順
        ld (tmp32 + 2),de
        ld de,ipstr
        ld hl,tmp32
        ld b,4
.o:     push bc
        push hl
        ld a,(hl)
        ld (num8),a
        xor a
        ld (num8 + 1),a
        ld (num8 + 2),a
        ld (num8 + 3),a
        ld hl,num8
        call u32dec             ; DE に書いて、DE は 0 の位置
        pop hl
        pop bc
        inc hl
        ld a,b
        cp 1
        jr z,.e
        ld a,'.'
        ld (de),a
        inc de
.e:     djnz .o
        ret

; ---------------------------------------------------------------- ドライブ
; SD カードのドライブを探す -> sddrv (Cy=1: ない)
;  ESERAMair (いまのドライブのドライバ) でも、昔の MSX-DOS のドライバ (FDD、デバイス番号 0) でもない、
;  デバイスを使う Nextor のドライバのドライブ。_GDRVR は使わない (SD Mapper のドライバを問い合わせると止まることがあった)。
find_sd:
        ld a,(curdrv)
        ld hl,gbuf
        ld c,_GDLI
        call BDOS
        ld a,(gbuf + 1)
        ld (eseslot),a
        xor a
.l:     ld (drvi),a
        ld hl,gbuf
        ld c,_GDLI
        call BDOS
        or a
        jr nz,.n
        ld a,(gbuf + 0)
        cp 1                    ; ドライバに割り当て済み
        jr nz,.n
        ld a,(gbuf + 4)
        or a
        jr z,.n                 ; FDD
        ld a,(eseslot)
        ld b,a
        ld a,(gbuf + 1)
        cp b
        jr z,.n                 ; ESERAMair
        ld a,(drvi)
        ld (sddrv),a
        or a
        ret
.n:     ld a,(drvi)
        inc a
        cp 8
        jr c,.l
        scf
        ret

; SD カードの空きと全体 (KB) -> freekb / totkb
get_free:
        ld a,(sddrv)
        inc a
        ld e,a
        ld c,_ALLOC
        call BDOS               ; A = 1 クラスタのセクタ数、DE = 全クラスタ、HL = 空きクラスタ
        push af
        srl a                   ; 1 クラスタの KB (2 のべき)
        jr nz,.ck
        inc a
.ck:    ld (clkb),a
        pop af
        push de
        push af
        call mul16x8            ; 空き -> C:HL (セクタ数)
        ld de,freekb
        call .kb
        pop af
        pop hl
        call mul16x8
        ld de,totkb
; C:HL セクタ -> KB (1 セクタ 512 バイト) を DE に 4 バイトで
.kb:    srl c
        rr h
        rr l
        ex de,hl
        ld (hl),e
        inc hl
        ld (hl),d
        inc hl
        ld (hl),c
        inc hl
        ld (hl),0
        ret

; 空きは起動したときに 1 回だけ数え (_ALLOC は大きな SD カードだと FAT を全部読むので数秒かかる)、
;  あとは書いたり消したりしたぶんを足し引きする (2026-12-14: HELLO 1 回に 3.9 秒かかっていた)

; argp のファイルの大きさを、クラスタ単位の KB で tmp32 に (ない・フォルダなら 0)
old_size:
        ld hl,0
        ld (tmp32),hl
        ld (tmp32 + 2),hl
        ld de,(argp)
        ld b,0
        ld ix,fib
        ld c,_FFIRST
        call BDOS
        or a
        ret nz
        ld hl,fib + 21

; HL の 4 バイトの大きさ (バイト) を、クラスタ単位に切り上げた KB で tmp32 に
size_kb:
        ld de,tmp32
        ld bc,4
        ldir
        ld hl,(tmp32)           ; 1023 を足して 1024 で割る
        ld de,1023
        add hl,de
        ld (tmp32),hl
        ld hl,(tmp32 + 2)
        ld de,0
        adc hl,de
        ld (tmp32 + 2),hl
        ld b,10
.sh:    ld hl,tmp32 + 3
        srl (hl)
        dec hl
        rr (hl)
        dec hl
        rr (hl)
        dec hl
        rr (hl)
        djnz .sh
        ld a,(clkb)             ; クラスタの KB に切り上げる
        dec a
        ld e,a
        ld d,0
        ld hl,(tmp32)
        add hl,de
        ld (tmp32),hl
        ld hl,(tmp32 + 2)
        ld de,0
        adc hl,de
        ld (tmp32 + 2),hl
        ld a,(clkb)
        dec a
        cpl
        ld hl,tmp32
        and (hl)
        ld (hl),a
        ret

; freekb += tmp32
free_add:
        ld hl,(freekb)
        ld de,(tmp32)
        add hl,de
        ld (freekb),hl
        ld hl,(freekb + 2)
        ld de,(tmp32 + 2)
        adc hl,de
        ld (freekb + 2),hl
        ret

; freekb -= tmp32 (0 より小さくはしない)
free_sub:
        ld hl,(freekb)
        ld de,(tmp32)
        or a
        sbc hl,de
        ld (freekb),hl
        ld hl,(freekb + 2)
        ld de,(tmp32 + 2)
        sbc hl,de
        ld (freekb + 2),hl
        ret nc
        ld hl,0
        ld (freekb),hl
        ld (freekb + 2),hl
        ret

; HL * A -> C:HL
mul16x8:
        ex de,hl
        ld hl,0
        ld c,0
        ld b,8
.m:     add hl,hl
        rl c
        rla
        jr nc,.n
        add hl,de
        jr nc,.n
        inc c
.n:     djnz .m
        ret

; ---------------------------------------------------------------- 画面 (SCREEN 0、40 桁)
scr_init:
        ld a,40
        ld (LINL40),a
        call INITXT
        call ERAFNK
        ld hl,s_title
        ld de,0101h
        call print_at
        ld hl,s_rule
        ld de,0102h
        call print_at
        ld hl,s_rule
        ld de,0105h
        call print_at
        ld hl,s_esc
        ld de,0117h
        jp print_at

; 3・4 行目: IP、SD のドライブ、空き
draw_head:
        call lb_start
        ld hl,s_ip
        call lb_str
        ld hl,ipstr
        call lb_str
        ld hl,s_port
        call lb_str
        ld a,(sddrv)
        add a,'A'
        call lb_chr
        ld a,':'
        call lb_chr
        ld hl,tline
        ld de,0103h
        call print_at
        call lb_start
        ld hl,s_free
        call lb_str
        ld hl,freekb
        call lb_mb
        ld hl,s_slash
        call lb_str
        ld hl,totkb
        call lb_mb
        ld hl,tline
        ld de,0104h
        jp print_at

; 6 行目: いまの様子
set_msg:
        ld de,0106h
        jp print_at

; HL の文字列を (D 桁目, E 行目) から 39 文字ぶん (足りなければ空白で埋める)
print_at:
        push hl
        ex de,hl
        call POSIT
        pop hl
        ld b,39
.l:     ld a,(hl)
        or a
        jr z,.pad
        call CHPUT
        inc hl
        djnz .l
        ret
.pad:   ld a,' '
        call CHPUT
        djnz .pad
        ret

; ---- ログ (8 行目から LOGN 行)
log_clear:
        ld hl,logbuf
        ld de,logbuf + 1
        ld bc,LOGN * LOGW - 1
        ld (hl),0
        ldir
        ret

; HL の見出し + 引数のパスを 1 行足す
log_path:
        push hl
        call lb_start
        pop hl
        call lb_str
        ld hl,(argp)
        call lb_str
        ld hl,tline
; HL の行を足す (上へずらして全部描き直す)
log_add:
        push hl
        ld hl,logbuf + LOGW
        ld de,logbuf
        ld bc,(LOGN - 1) * LOGW
        ldir
        pop hl
        call log_put
        ld hl,logbuf
        ld e,8
        ld b,LOGN
        jr log_draw
; HL の行で最後の行を書き換える (その行だけ描き直す)
log_last:
        call log_put
        ld hl,logbuf + (LOGN - 1) * LOGW
        ld e,8 + LOGN - 1
        ld b,1
        jr log_draw
log_put:
        ld de,logbuf + (LOGN - 1) * LOGW
        ld b,LOGW - 1
.c:     ld a,(hl)
        ld (de),a
        or a
        jr z,.e
        inc hl
        inc de
        djnz .c
        xor a
        ld (de),a
.e:     ret
; HL のログから B 行を E 行目から描く
log_draw:
.d:     push bc
        push hl
        push de
        ld d,1
        call print_at
        pop de
        pop hl
        ld bc,LOGW
        add hl,bc
        inc e
        pop bc
        djnz .d
        ret

; ---------------------------------------------------------------- 文字列
; tline に組み立てる
lb_start:
        ld hl,tline
        ld (lbp),hl
        ld (hl),0
        ret
lb_chr: ld hl,(lbp)
        ld (hl),a
        inc hl
        ld (hl),0
        ld (lbp),hl
        ret
lb_str: ld a,(hl)
        or a
        ret z
        push hl
        call lb_chr
        pop hl
        inc hl
        jr lb_str
lb_hex: push af
        rrca
        rrca
        rrca
        rrca
        call .n
        pop af
.n:     and 0Fh
        add a,'0'
        cp '9' + 1
        jr c,.d
        add a,7
.d:     jp lb_chr
; HL の 4 バイトの数を 10 進で
lb_u32: ld de,(lbp)
        call u32dec
        ld (lbp),de
        ret
; HL の KB を MB で ("1,812MB" ではなく "1812MB")
lb_mb:  call lb_mbn
        ld hl,s_mb
        jp lb_str
; HL の KB を MB の数だけで ("1812")
lb_mbn: ld de,tmp32
        ld bc,4
        ldir
        ld b,10
.s:     ld hl,tmp32 + 3
        srl (hl)
        dec hl
        rr (hl)
        dec hl
        rr (hl)
        dec hl
        rr (hl)
        djnz .s
        ld hl,tmp32
        jp lb_u32

; HL の 4 バイトの数 (下位から) -> DE に 10 進の文字列 (DE は最後の 0 を指す)
u32dec:
        push de
        ld de,dtmp
        ld bc,4
        ldir
        pop de
        ld b,0
.d:     push bc
        push de
        call div10
        pop de
        pop bc
        add a,'0'
        push af
        inc b
        ld hl,dtmp
        ld a,(hl)
        inc hl
        or (hl)
        inc hl
        or (hl)
        inc hl
        or (hl)
        jr nz,.d
.o:     pop af
        ld (de),a
        inc de
        djnz .o
        xor a
        ld (de),a
        ret

; dtmp (4 バイト) を 10 で割る -> A = 余り
div10:
        xor a
        ld b,32
.l:     ld hl,dtmp
        sla (hl)
        inc hl
        rl (hl)
        inc hl
        rl (hl)
        inc hl
        rl (hl)
        rla
        cp 10
        jr c,.n
        sub 10
        ld hl,dtmp
        inc (hl)
.n:     djnz .l
        ret

; HL の 10 進の文字列 -> putrem (Cy=1: 数でない)
parse_u32:
        xor a
        ld (putrem),a
        ld (putrem + 1),a
        ld (putrem + 2),a
        ld (putrem + 3),a
        ld a,(hl)
        sub '0'
        cp 10
        ccf
        ret c                   ; 最初が数字でない
.l:     ld a,(hl)
        sub '0'
        cp 10
        jr nc,.e
        push hl
        push af
        ; putrem = putrem * 10 + A
        ld hl,putrem
        ld de,dtmp
        ld bc,4
        ldir                    ; dtmp = x
        call .x2                ; putrem = 2x
        ld hl,putrem            ; dtmp = 2x
        ld de,dtmp
        ld bc,4
        ldir
        call .x2
        call .x2                ; putrem = 8x
        ld de,dtmp              ; + 2x
        call .add
        pop af
        ld (dtmp),a
        xor a
        ld (dtmp + 1),a
        ld (dtmp + 2),a
        ld (dtmp + 3),a
        call .add
        pop hl
        inc hl
        jr .l
.e:     or a
        ret
.x2:    ld hl,putrem
        sla (hl)
        inc hl
        rl (hl)
        inc hl
        rl (hl)
        inc hl
        rl (hl)
        ret
.add:   ld hl,putrem
        ld de,dtmp
        ld b,4
        or a
.a:     ld a,(de)
        adc a,(hl)
        ld (hl),a
        inc hl
        inc de
        djnz .a
        ret

; HL の 4 バイトから BC を引く
sub32_bc:
        ld a,(hl)
        sub c
        ld (hl),a
        inc hl
        ld a,(hl)
        sbc a,b
        ld (hl),a
        inc hl
        ld a,(hl)
        sbc a,0
        ld (hl),a
        inc hl
        ld a,(hl)
        sbc a,0
        ld (hl),a
        ret

; HL の 4 バイトが 0 なら Z
is_zero32:
        ld a,(hl)
        inc hl
        or (hl)
        inc hl
        or (hl)
        inc hl
        or (hl)
        ret

; HL の長さ -> BC
strlen:
        ld bc,0
.l:     ld a,(hl)
        or a
        ret z
        inc hl
        inc bc
        jr .l

; HL と DE の文字列が同じなら Z
strcmp:
        ld a,(de)
        cp (hl)
        ret nz
        or a
        ret z
        inc hl
        inc de
        jr strcmp

; ---------------------------------------------------------------- データ
tparm:  db 0, 0, 0, 0           ; 相手の IP (0.0.0.0 = だれでも)
        dw 0                    ; 相手のポート
        dw PORT                 ; こちらのポート
        dw 0                    ; タイムアウト (おまかせ)
        db 1                    ; 待ち受け
        dw 0

s_tcpip:    db "TCP/IP", 0
s_title:    db " SD LINK  V0.1  (ERA Launcher)", 0
s_rule:     db "---------------------------------------", 0
s_esc:      db " ESC: ﾗﾝﾁｬｰﾆ ﾓﾄﾞﾙ", 0
s_ip:       db " IP ", 0
s_port:     db ":8001   SD ", 0
s_free:     db " ｱｷ ", 0
s_slash:    db " / ", 0
s_mb:       db "MB", 0
s_kb:       db "KB", 0
s_q:        db "?", 0
s_star:     db "*.*", 0
s_crlf:     db 0Dh, 0Ah
s_wait:     db " PC ﾉ ERA Launcher ｶﾗ ｿｳｻ ｼﾃｸﾀﾞｻｲ", 0
s_conn:     db " PC ﾄ ﾂﾅｶﾞｯﾃｲﾏｽ", 0
s_anykey:   db " ﾅﾆｶ ｷｰｦ ｵｽﾄ ﾗﾝﾁｬｰﾆ ﾓﾄﾞﾘﾏｽ", 0
s_e_dos1:   db " MSX-DOS2 ﾃﾞ ｳｺﾞｲﾃｲﾏｾﾝ (SD Mapper ﾅｼ?)", 0
s_e_nosd:   db " SD ｶｰﾄﾞ ﾉ ﾄﾞﾗｲﾌﾞ ｶﾞ ﾐﾂｶﾘﾏｾﾝ", 0
s_e_notcp:  db " TCP/IP ｶﾞ ﾂｶｴﾏｾﾝ (ESERAMair v1.4~)", 0
s_e_listen: db " ﾏﾁｳｹ ｦ ﾋﾗｹﾏｾﾝ (TCP/IP ﾉ ｴﾗｰ)", 0
s_lwait:    db " ﾏﾁｳｹ ﾉ ｼﾞｭﾝﾋﾞｦ ﾏｯﾃｲﾏｽ (ESC: ﾔﾒﾙ)", 0
s_e_esc:    db "ﾁｭｳｼ ", 0
s_l_put:    db "ｶｷｺﾐ ", 0
s_l_del:    db "ｹｽ   ", 0
s_l_mkdir:  db "ﾌｫﾙﾀﾞ ", 0
s_l_cut:    db "ｷﾚﾀ  ", 0
s_l_wfail:  db "ｼｯﾊﾟｲ ", 0
s_c_hello:  db "HELLO", 0
s_sdcfile:  db "A:", 5Ch, "AIRDESK.SDC", 0
s_c_list:   db "LIST", 0
s_c_put:    db "PUT", 0
s_c_del:    db "DEL", 0
s_c_mkdir:  db "MKDIR", 0
s_c_rmdir:  db "RMDIR", 0
s_c_quit:   db "QUIT", 0
s_c_frag:   db "FRAG", 0
s_c_defrag: db "DEFRAG", 0
s_r_frag:   db "ERR FRAG", 0
s_l_defrag: db "ﾃﾞﾌﾗｸﾞ ", 0
s_l_dfok:   db "ﾃﾞﾌﾗｸﾞｽﾞﾐ ", 0
s_l_dfail:  db "ﾃﾞﾌﾗｸﾞﾃﾞｷｽﾞ ", 0
s_tmpn:     db "SDLTMP"
s_tmpx:     db ".TMP", 0
s_r_hello:  db "SDLINK 1 ", 0
s_r_ok:     db "OK", 0
s_r_go:     db "GO", 0
s_r_bye:    db "BYE", 0
s_r_end:    db ".", 0
s_r_err:    db "ERR ", 0
s_r_cmd:    db "ERR COMMAND", 0
s_r_param:  db "ERR PARAM", 0
s_r_drive:  db "ERR DRIVE", 0

        include "airdeskq.inc"

; ---- 変数
savesp:     dw 0
tfn:        db 0
tslotw:     db 0                ; ld iy,(tslotw) で IY の上位 = スロット
tslot:      db 0
tent:       dw 0
conn:       db 0
online:     db 0
curdrv:     db 0
sddrv:      db 0
eseslot:    db 0
drvi:       db 0
fh:         db 0
linelen:    db 0
argp:       dw 0
fh2:        db 0
tmpi:       db 0
extn:       dw 0
clus:       dw 0
iter:       dw 0
cpkb:       dw 0
clkb:       db 1
namep:      dw 0
tmpend:     dw 0
rxn:        dw 0
rxp:        dw 0
dfill:      dw 0
want:       dw 0
idlecnt:    dw 0
lbp:        dw 0
putrem:     ds 4
puttot:     ds 4
freeok:     db 0
freekb:     ds 4
totkb:      ds 4
tmp32:      ds 4
dtmp:       ds 4
num8:       ds 4
ipstr:      ds 16
last:

; ---- 大きな作業場所 (ファイルには入れない)
rxbuf       equ last
dbuf        equ rxbuf + RXSZ
linebuf     equ dbuf + DSZ
patbuf      equ linebuf + LINEMAX + 2
tline       equ patbuf + LINEMAX + 8
fib         equ tline + 64
gbuf        equ fib + 64
logbuf      equ gbuf + 64
obuf        equ logbuf + LOGN * LOGW
work_end    equ obuf + OBUFSZ
        assert work_end <= 0D600h
