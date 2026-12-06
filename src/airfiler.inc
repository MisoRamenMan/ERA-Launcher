; ===========================================================================
;  airfiler.inc  -  PCﾌｫﾙﾀﾞ (ファイラー) の画面。airdesk.asm に include する
;
;  ランチャーで PCﾌｫﾙﾀﾞ を選ぶか、AIRPC.BAS が BFF2h-BFF3h に "PC" を書いてから AIRDESK.BAS を
;  起動すると、この画面になる。ESC でランチャーの一覧に戻る (BASIC には戻らない)。
;  PC (ERA Launcher の PcShare.cs) とのやりとり:
;     AIRFS.REQ "AIRFS <seq> LIST <ページ|-1>|OPEN <n>|RUN <n>|COPY <n>|FDD <n>|UP"
;     AIRFS.STS "AIRFS <seq> LIST|WAIT <秒>|RUN|FDD|ERR <説明>"、AIRFS.LST に一覧
;  RUN / FDD の返事が来たら 9002h = 3 (9003h に RUN / COPY / FDD、900Ch にファイル名) で BASIC に戻り、
;  AIRDESK.BAS が AIRRUN.BAS を起動する。
; ===========================================================================

FTOP        equ LTOP        ; 一覧の最初の行 (ランチャーと同じ)
FROWS       equ LROWS       ; 一覧の行数 (16。PcShare.MsxPageSize と同じ)
FSTAT       equ 24          ; 知らせの行
FLSTMAX     equ 1200
FSBMAX      equ 80
MX          equ 16          ; ファイルの操作を選ぶ枠
MW          equ 52
MY          equ 10

filer:  xor a
        ld (launch),a
        ld (fquit),a
        ld (fnr),a
        ld (fcur),a
        ld (fpg),a
        ld (fnp),a
        ld (fpage),a
        ld (fmsg),a
        ld (fpath),a
        ld hl,0
        ld (ftotal),hl
        inc a
        ld (infil),a
        ld hl,f_stk
        ld (stkfn),hl
        call fs_seq
        call fs_draw_all
        ld hl,s_c_list0
        call fs_setcmd
        xor a
        ld (fcl),a
        ; そのまま f_req へ

; freqs を PC に頼み、返事に合わせて画面を変える
f_req:  call fs_ask
        ld a,(frs)
        cp 'L'
        jr z,.list
        cp 'R'
        jr z,.run
        cp 'F'
        jr z,.run
        call fs_status
        jp f_idle
.list:  call fs_list
        ld a,(fcl)
        ld hl,fnr
        cp (hl)
        jr c,.c
        ld a,(hl)
        or a
        jr z,.c
        dec a
.c:     ld (fcur),a
        call fs_info
        call fs_rows
        call fs_status
        jp f_idle
.run:   ld hl,(fword)
        ld de,r_id
        ld b,8
        call strncpy
        ld a,(fcur)
        call fs_name
        ld de,r_title
        ld b,40
        call strncpy
        ld a,3
        ld (r_code),a
        jp quit

; ---------------------------------------------------------------- ファイラーのループ
f_idle: call trig_bits
        ld (lastbits),a
        call KILBUF
floop:  ei
        halt
        call req_due
        ld a,(launch)
        or a
        jp nz,go_app
        ld a,(fquit)
        or a
        jp nz,f_back
        ld hl,clkcnt
        dec (hl)
        jr nz,.stk
        ld (hl),30
        call clock
.stk:   call stick
        ld a,(fpage)            ; ページを変える (f_stk が決める。ページ + 1)
        or a
        jr z,.k
        dec a
        ld l,a
        ld h,0
        xor a
        ld (fpage),a
        ld de,s_c_list
        call fs_mkcmd
        jp f_req
.k:     call trig_bits
        ld b,a
        ld a,(lastbits)
        cpl
        and b
        ld c,a
        ld a,b
        ld (lastbits),a
        bit 0,c
        jp nz,f_ret
        bit 1,c
        jp nz,f_up
        call CHSNS
        jp z,floop
        call CHGET
        cp 27
        jp z,f_back
        cp 13
        jp z,f_ret
        cp ' '
        jp z,f_ret
        cp 8
        jp z,f_up
        jp floop

; ESC (や PC からの QUIT): ランチャーの一覧へ
f_back: xor a
        ld (infil),a
        ld (fquit),a
        ld hl,l_stk
        ld (stkfn),hl
        call draw_all
        call trig_now
        ld (lasttrig),a
        call KILBUF
        jp loop

; RET: フォルダなら開く、ファイルなら操作を選ぶ
f_ret:  ld a,(fnr)
        or a
        jr nz,.has
        ld hl,s_c_list0         ; 一覧がない (PC が答えなかった): もう一度
        call fs_setcmd
        xor a
        ld (fcl),a
        jp f_req
.has:   call fs_curtype
        cp 'U'
        jr z,.open
        cp 'D'
        jr z,.open
        call menu
        jr z,.cancel
        xor a
        ld (fcl),a
        jp f_req
.open:  call fs_index
        ld de,s_c_open
        call fs_mkcmd
        xor a
        ld (fcl),a
        jp f_req
.cancel:
        call fs_rows
        call fs_status
        jp f_idle

; BS: 上のフォルダへ
f_up:   ld hl,s_c_up
        call fs_setcmd
        xor a
        ld (fcl),a
        jp f_req

; カーソルキー / スティック (A = 方向)
f_stk:  ld b,a
        ld a,(fnr)
        or a
        ret z
        ld a,b
        cp 1
        jr z,.up
        cp 5
        jr z,.dn
        cp 7
        jr z,.lf
        cp 3
        jr z,.rt
        ret
.up:    ld a,(fcur)
        or a
        jr z,.pup
        dec a
        jr fs_curto
.pup:   ld a,FROWS - 1          ; 前のページの最後へ
        jr .prev
.lf:    xor a
.prev:  ld (fcl),a
        ld a,(fpg)
        or a
        ret z
        ld (fpage),a            ; (fpg - 1) + 1
        ret
.dn:    ld a,(fcur)
        inc a
        ld hl,fnr
        cp (hl)
        jr c,fs_curto
        xor a                   ; 次のページの先頭へ
        jr .next
.rt:    xor a
.next:  ld (fcl),a
        ld a,(fnp)
        ld b,a
        ld a,(fpg)
        inc a
        cp b
        ret nc
        inc a
        ld (fpage),a            ; (fpg + 1) + 1
        ret

; カーソルを A 行目へ
fs_curto:
        ld b,a
        ld a,(fcur)
        ld c,a
        ld a,b
        ld (fcur),a
        ld a,c
        call fs_row
        ld a,(fcur)
        jp fs_row

; ボタン: A のビット 0 = A ボタン (ポート 1 / 2)、ビット 1 = B ボタン
trig_bits:
        ld a,1
        call GTTRIG
        push af
        ld a,2
        call GTTRIG
        pop bc
        or b
        and 1
        push af
        ld a,3
        call GTTRIG
        push af
        ld a,4
        call GTTRIG
        pop bc
        or b
        and 2
        pop bc
        or b
        ret

; ---------------------------------------------------------------- ファイルの操作を選ぶ (SOFARUN 風)
; -> NZ = freqs に依頼を作った、Z = やめた
menu:   call fs_curtype
        ld hl,mt_bin
        cp 'B'
        jr z,.t
        cp 'N'
        jr z,.t
        ld hl,mt_dsk            ; ROM はそのほかと同じ (FDD にコピーだけ。SCC カートリッジで起動するのはやめた)
        cp 'K'
        jr z,.t
        ld hl,mt_oth
.t:     ld (mtab),hl
        ld a,(hl)
        ld (mnum),a
        xor a
        ld (mcur),a
        ld a,(mnum)
        add a,4
        ld e,a
        ld d,MW
        ld bc,MX * 256 + MY
        ld a,NAVY
        call fillcells
        ld a,A_LBL
        ld (tattr),a
        ld c,MY
        ld a,G_TL
        ld e,G_TR
        call boxrule
        ld c,MY + 2
        ld a,G_LT
        ld e,G_RT
        call boxrule
        ld a,(mnum)
        add a,MY + 3
        ld c,a
        ld a,G_BL
        ld e,G_BR
        call boxrule
        ld c,MY + 1
.s:     ld a,c
        cp MY + 2
        jr z,.sn
        push bc
        ld b,MX
        call vbar
        pop bc
        push bc
        ld b,MX + MW - 1
        call vbar
        pop bc
.sn:    inc c
        ld a,(mnum)
        add a,MY + 3
        cp c
        jr nz,.s
        ld bc,(MX + 2) * 256 + MY + 1
        ld a,A_CLK
        call at
        ld a,(fcur)
        call fs_name
        ld b,MW - 4
        call textn
        call m_items
        ld hl,m_stk
        ld (stkfn),hl
        call trig_bits
        ld (lastbits),a
        call KILBUF
.l:     ei
        halt
        call req_due
        ld a,(launch)
        ld hl,fquit
        or (hl)
        jp nz,.cancel
        ld hl,clkcnt
        dec (hl)
        jr nz,.k0
        ld (hl),30
        call clock
.k0:    call stick
        call trig_bits
        ld b,a
        ld a,(lastbits)
        cpl
        and b
        ld c,a
        ld a,b
        ld (lastbits),a
        bit 0,c
        jr nz,.sel
        bit 1,c
        jr nz,.cancel
        call CHSNS
        jr z,.l
        call CHGET
        cp 27
        jr z,.cancel
        cp 8
        jr z,.cancel
        cp 13
        jr z,.sel
        cp ' '
        jr z,.sel
        jr .l
.sel:   ld a,(mcur)
        call m_ent              ; HL = 表示、DE = 依頼
        ld a,d
        or e
        jr z,.cancel
        push de
        call fs_index
        pop de
        call fs_mkcmd
        ld hl,f_stk
        ld (stkfn),hl
        or 1
        ret
.cancel:
        ld hl,f_stk
        ld (stkfn),hl
        xor a
        ret

; 枠の横線: C 行目、左端 A、右端 E
boxrule:
        ld hl,linebuf
        ld (hl),a
        inc hl
        ld b,MW - 2
.l:     ld (hl),G_H
        inc hl
        djnz .l
        ld (hl),e
        ld a,MW
        ld (rn),a
        ld a,MX
        ld (tcol),a
        ld a,c
        ld (trow),a
        jp render

m_items:
        ld a,(mnum)
        ld b,a
        ld c,0
.l:     push bc
        ld a,c
        call m_item
        pop bc
        inc c
        djnz .l
        ret

; A 番目の操作の行
m_item: ld (rowapp),a
        add a,MY + 3
        ld (rowy),a
        ld a,(rowapp)
        ld b,a
        ld a,(mcur)
        cp b
        ld a,NAVY
        jr nz,.b
        ld a,MAGENTA
.b:     ld (rowbg),a
        ld b,MX + 1
        ld a,(rowy)
        ld c,a
        ld d,MW - 2
        ld e,1
        ld a,(rowbg)
        call fillcells
        ld a,(rowy)
        ld c,a
        ld b,MX + 3
        ld a,WHITE * 16
        call rowat
        ld a,(rowapp)
        call m_ent
        jp text

; A 番目の操作 -> HL = 表示、DE = 依頼 (0 = やめる)
m_ent:  ld hl,(mtab)
        inc hl
        add a,a
        add a,a
        ld e,a
        ld d,0
        add hl,de
        ld e,(hl)
        inc hl
        ld d,(hl)
        inc hl
        push de
        ld e,(hl)
        inc hl
        ld d,(hl)
        pop hl
        ret

m_stk:  cp 1
        jr z,.up
        cp 5
        ret nz
        ld a,(mcur)
        inc a
        ld hl,mnum
        cp (hl)
        ret nc
        jr .mv
.up:    ld a,(mcur)
        or a
        ret z
        dec a
.mv:    ld b,a
        ld a,(mcur)
        ld c,a
        ld a,b
        ld (mcur),a
        ld a,c
        call m_item
        ld a,(mcur)
        jp m_item

; ---------------------------------------------------------------- 画面
fs_draw_all:
        call cls_navy
        call frame              ; 上はランチャーと同じ (ディスク・ドライブ・スロット・時計)
        call draw_info
        ld hl,fkeys
        call keybar
        ld a,0FFh
        ld (clklast),a
        call clock
        call fs_info
        call fs_rows
        jp fs_status

; 6 行目 (ランチャーでは自動起動など): PCﾌｫﾙﾀﾞ を開いていること・場所・ページ・項目の数
fs_info:
        ld bc,1 * 256 + 6
        ld d,83
        ld e,1
        ld a,NAVY
        call fillcells
        ld bc,2 * 256 + 6
        ld a,A_CLK
        call at
        ld a,G_FOLD
        call chr
        ld a,' '
        call chr
        ld hl,s_ftitle
        call text
        ld bc,14 * 256 + 6
        ld a,A_LBL
        call at
        ld hl,s_f_place
        call text
        ld bc,20 * 256 + 6
        ld a,A_TXT
        call at
        ld hl,fpath
        ld b,38
        call textn
        ld bc,59 * 256 + 6
        ld a,A_LBL
        call at
        ld hl,s_f_page
        call text
        call fs_wline
        ld a,(fnp)
        or a
        jr z,.np0
        ld a,(fpg)
        inc a
        call num8
        ld hl,numbuf
        call app_str
        ld a,'/'
        call app_chr
        ld a,(fnp)
        call num8
        ld hl,numbuf
        call app_str
.np0:   ld bc,66 * 256 + 6
        ld a,A_TXT
        call at
        ld hl,wline
        ld b,5
        call textn
        ld bc,72 * 256 + 6
        ld a,A_LBL
        call at
        ld hl,s_f_items
        call text
        call fs_wline
        ld hl,(ftotal)
        call num16
        ld hl,numbuf
        call app_str
        ld hl,s_ko
        call app_str
        ld bc,78 * 256 + 6
        ld a,A_TXT
        call at
        ld hl,wline
        ld b,6
        jp textn

fs_wline:
        ld hl,wline
fs_dst: ld (dstp),hl
        ld (hl),0
        xor a
        ld (dcnt),a
        ret

fs_rows:
        ld c,0
.l:     push bc
        ld a,c
        ld hl,fnr
        cp (hl)
        jr nc,.blank
        call fs_row
        jr .n
.blank: ld a,c
        add a,FTOP
        ld c,a
        ld b,1
        ld d,82
        ld e,1
        ld a,NAVY
        call fillcells
.n:     pop bc
        inc c
        ld a,c
        cp FROWS
        jr nz,.l
        ld a,(fnr)
        or a
        jr nz,.arr
        ld bc,6 * 256 + FTOP + 1
        ld a,A_DIM
        call at
        ld hl,s_f_nothing
        call text
.arr:   ld bc,83 * 256 + FTOP
        ld a,A_CLK
        call at
        ld a,(fpg)
        or a
        ld a,' '
        jr z,.u
        ld a,G_UP
.u:     call chr
        ld bc,83 * 256 + FTOP + FROWS - 1
        ld a,A_CLK
        call at
        ld a,(fnp)
        ld b,a
        ld a,(fpg)
        inc a
        cp b
        ld a,' '
        jr nc,.d
        ld a,G_DN
.d:     jp chr

; A 行目の項目
fs_row: ld (rowapp),a
        add a,FTOP
        ld (rowy),a
        ld a,(rowapp)
        ld b,a
        ld a,(fcur)
        cp b
        ld a,NAVY
        jr nz,.bg
        ld a,MAGENTA
.bg:    ld (rowbg),a
        ld b,1
        ld a,(rowy)
        ld c,a
        ld d,82
        ld e,1
        ld a,(rowbg)
        call fillcells
        ld a,(rowapp)
        call fs_typeof
        call ficon
        ld a,(hl)
        inc hl
        ld e,(hl)
        push af
        ld a,(rowy)
        ld c,a
        ld b,4
        ld a,e
        call rowat
        pop af
        call chr
        ld a,(rowy)
        ld c,a
        ld b,6
        ld a,WHITE * 16
        call rowat
        ld a,(rowapp)
        call fs_name
        ld b,44
        call textn
        ld a,(rowapp)
        call fs_typeof
        call fkind
        push hl
        ld a,(rowy)
        ld c,a
        ld b,66
        ld a,(rowbg)
        cp MAGENTA
        ld a,GRAY * 16
        jr nz,.k
        ld a,WHITE * 16
.k:     call rowat
        pop hl
        ld b,8
        jp textn

; 種類 A -> HL = (アイコン, 色)
ficon:  ld c,a
        ld hl,ficons
.l:     ld a,(hl)
        or a
        jr z,.d
        cp c
        inc hl
        ret z
        inc hl
        inc hl
        jr .l
.d:     inc hl
        ret

; 種類 A -> HL = 種類の表示
fkind:  ld c,a
        ld hl,fkinds
.l:     ld a,(hl)
        or a
        ret z
        inc hl
        cp c
        ret z
        call strskip
        jr .l

fs_curtype:
        ld a,(fcur)
; A 番目の項目の種類 -> A
fs_typeof:
        ld e,a
        ld d,0
        ld hl,ftype
        add hl,de
        ld a,(hl)
        ret

; A 番目の項目の名前 -> HL
fs_name:
        ld l,a
        ld h,0
        add hl,hl
        ld de,fnam
        add hl,de
        ld a,(hl)
        inc hl
        ld h,(hl)
        ld l,a
        ret

; PC での番号 (ページ x 16 + カーソル) -> HL
fs_index:
        ld a,(fpg)
        ld l,a
        ld h,0
        add hl,hl
        add hl,hl
        add hl,hl
        add hl,hl
        ld a,(fcur)
        ld e,a
        ld d,0
        add hl,de
        ret

; 知らせの行 (fmsg)
fs_status:
        ld hl,fmsg
        ld a,A_CLK
        jr fs_line
fs_note:
        ld a,A_DIM
fs_line:
        push hl
        ld bc,2 * 256 + FSTAT
        call at
        pop hl
        ld b,80
        jp textn

; ---------------------------------------------------------------- 依頼を作る
; HL の依頼 (数なし) を freqs へ
fs_setcmd:
        ld (fword),hl
        ld de,freqs
        ld b,30
        jp strncpy

; DE の依頼 + " " + HL の数 を freqs へ
fs_mkcmd:
        ld (fword),de
        call num16
        ld hl,freqs
        call fs_dst
        ld hl,(fword)
        call app_str
        ld a,' '
        call app_chr
        ld hl,numbuf
        jp app_str

; HL (0-65535) -> numbuf (10 進、先頭の 0 なし)
num16:  ld de,numbuf
        ld ix,p10_16
        ld b,5
        ld c,0
.d:     push bc
        ld c,(ix + 0)
        ld b,(ix + 1)
        xor a
.s:     sbc hl,bc
        jr c,.e
        inc a
        jr .s
.e:     add hl,bc
        pop bc
        ld (digit),a
        or c
        jr nz,.w
        ld a,b
        cp 1
        jr nz,.nx               ; 最後の桁だけは 0 でも書く
.w:     ld a,(digit)
        add a,'0'
        ld (de),a
        inc de
        ld c,1
.nx:    inc ix
        inc ix
        djnz .d
        xor a
        ld (de),a
        ret

; ---------------------------------------------------------------- PC とのやりとり
; 前の AIRFS.REQ の番号を fseq に (なければ 0)
fs_seq: ld hl,0
        ld (fseq),hl
        ld hl,n_req
        call fs_load
        ret c
        ld de,s_fsmagic
        call aq_match
        ret nz
        call atoi
        ld (fseq),de
        ret

; HL の名前のファイルの最初の行を fsbuf へ -> HL = 行、Cy = 読めない
fs_load:
        call f_open
        scf
        ret nz
        ld de,fsbuf
        ld hl,FSBMAX
        call f_read
        push hl
        call f_close
        pop hl
        ld de,fsbuf
        add hl,de
        ld (hl),0
        ld hl,fsbuf
        call getline
        ex de,hl
        or a
        ret

; AIRFS.STS の返事 -> Cy = まだ、NC: HL = 返事 ("LIST" など)
fs_sts: ld hl,n_sts
        call fs_load
        ret c
        ld de,s_fsmagic
        call aq_match
        scf
        ret nz
        call atoi
        push hl
        ld hl,(fseq)
        or a
        sbc hl,de
        pop hl
        scf
        ret nz
        call skipsp
        or a
        ret

; freqs を AIRFS.REQ に書いて返事を待つ -> frs = L / R / F / E (ERR) / N (答えない)、fmsg
fs_ask: ld hl,(fseq)
        inc hl
        ld de,30001
        push hl
        or a
        sbc hl,de
        pop hl
        jr c,.s
        ld hl,1
.s:     ld (fseq),hl
        call num16
        call fs_wline
        ld hl,s_fsmagic
        call app_str
        ld hl,numbuf
        call app_str
        ld a,' '
        call app_chr
        ld hl,freqs
        call app_str
        ld a,13
        call app_chr
        ld a,10
        call app_chr
        ld hl,n_req
        call f_create
        jr z,.wr
        ld hl,s_e_req
        jp .err
.wr:    ld hl,wline
        call f_wstr
        call f_close
        ld hl,s_st_check
        call fs_note
        ld a,30                 ; 返事を待つ回数 (2 秒ごと、60 秒まで)。Wi-Fi が遅いと PC の最初の返事 (WAIT) までに 10 秒以上かかる
        ld (ftl),a
.wt:    ld b,120                ; 読みに行く間隔 (2 秒): PC が書く時と重なりにくくする
        call fs_frames
.rd:    call fs_sts
        jr nc,.got
        ld hl,ftl
        dec (hl)
        jr nz,.wt
        ld a,'N'
        ld (frs),a
        ld hl,s_e_none
        ld a,(fnr)
        or a
        jr nz,.n
        ld hl,s_e_none2
.n:     ld de,fmsg
        ld b,70
        jp strncpy
.got:   ld de,s_r_wait
        call aq_match
        jr nz,.nw
        ; PC がファイルを書くあいだ、ディスクに触らずに待つ
        call skipsp
        call atoi
        ld a,d
        or a
        ld a,e
        jr z,.w1
        ld a,255
.w1:    ld (fwsec),a
        call num8
        ld hl,fmsg
        call fs_dst
        ld hl,s_st_load
        call app_str
        ld hl,numbuf
        call app_str
        ld hl,s_st_sec
        call app_str
        ld hl,fmsg
        call fs_note
        xor a
        ld (fmsg),a
.ws:    ld a,(fwsec)
        or a
        jr z,.wd
        dec a
        ld (fwsec),a
        ld b,60
        call fs_frames
        jr .ws
.wd:    ld a,30
        ld (ftl),a
        jr .rd
.nw:    ld de,s_r_list
        call aq_match
        ld a,'L'
        jr z,.set
        ld de,s_r_run
        call aq_match
        ld a,'R'
        jr z,.set
        ld de,s_r_fdd
        call aq_match
        ld a,'F'
        jr z,.set
        ld de,s_r_err
        call aq_match
        jr nz,.err
        call skipsp
.err:   ld de,fmsg
        ld b,70
        call strncpy
        ld a,'E'
        ld (frs),a
        ret
.set:   ld (frs),a
        xor a
        ld (fmsg),a
        ret

; B フレーム待つ (時計は動かす。ディスクには触らない)
fs_frames:
.l:     ei
        halt
        push bc
        ld hl,clkcnt
        dec (hl)
        jr nz,.n
        ld (hl),30
        call clock
.n:     pop bc
        djnz .l
        ret

; AIRFS.LST -> fpath, fpg, fnp, ftotal, fnr, ftype, fnam
fs_list:
        xor a
        ld (fnr),a
        ld hl,n_lst
        call f_open
        jr nz,.bad
        ld de,flst
        ld hl,FLSTMAX
        call f_read
        push hl
        call f_close
        pop hl
        ld a,h
        or l
        jr z,.bad
        ld de,flst
        add hl,de
        ld (hl),0
        ld hl,flst
        call getline            ; AIRFS1
        push hl
        ex de,hl
        ld de,s_lstmagic
        call aq_match
        pop hl
        jr nz,.bad
        call getline            ; 今のフォルダ
        push hl
        ex de,hl
        ld de,fpath
        ld b,60
        call strncpy
        pop hl
        call getline            ; ページ,ページ数,項目数
        push hl
        ex de,hl
        call atoi
        ld a,e
        ld (fpg),a
        inc hl
        call atoi
        ld a,e
        ld (fnp),a
        inc hl
        call atoi
        ld (ftotal),de
        pop hl
.l:     ld a,(hl)
        or a
        ret z
        call getline            ; <種類><名前>
        ld a,(de)
        or a
        jr z,.l
        ld a,(fnr)
        cp FROWS
        ret nc
        push hl
        ld c,a
        ld b,0
        ld hl,ftype
        add hl,bc
        ld a,(de)
        ld (hl),a
        inc de
        ld hl,fnam
        add hl,bc
        add hl,bc
        ld (hl),e
        inc hl
        ld (hl),d
        ld hl,fnr
        inc (hl)
        pop hl
        jr .l
.bad:   xor a
        ld (fnr),a
        ld (fpg),a
        ld (fnp),a
        ld hl,0
        ld (ftotal),hl
        ld hl,s_badlst
        ld de,fpath
        ld b,60
        jp strncpy

; ---------------------------------------------------------------- データ
mt_bin: db 3
        dw s_m_run, s_c_run, s_m_copy, s_c_copy, s_m_quit, 0
mt_dsk: db 2
        dw s_m_fdd, s_c_fdd, s_m_quit, 0
mt_oth: db 2
        dw s_m_copy, s_c_copy, s_m_quit, 0
ficons: db 'U', G_UPA, YELLOW * 16
        db 'D', G_FOLD, CYAN * 16
        db 'B', G_DOC, WHITE * 16
        db 'N', G_APP, WHITE * 16
        db 'K', G_DISK, CYAN * 16
        db 'R', G_CHIP, YELLOW * 16
        db 0, ' ', GRAY * 16
fkinds: db 'D', "<DIR>", 0, 'B', "BAS", 0, 'N', "BIN", 0, 'K', "DSK", 0, 'R', "ROM", 0, 0
fkeys:  db "RET", 0, " ﾋﾗｸ ", 0
        db G_UPA, G_DNA, 0, " ｾﾝﾀｸ ", 0
        db G_LEFT, G_RIGHT, 0, " ﾍﾟｰｼﾞ ", 0
        db "BS", 0, " ｳｴﾉﾌｫﾙﾀﾞ ", 0
        db "ESC", 0, " ﾓﾄﾞﾙ ", 0
        db 0
p10_16: dw 10000, 1000, 100, 10, 1
n_req:  db "AIRFS   REQ"
n_sts:  db "AIRFS   STS"
n_lst:  db "AIRFS   LST"
s_fsmagic: db "AIRFS ", 0
s_lstmagic: db "AIRFS1", 0
s_ftitle: db "PCﾌｫﾙﾀﾞ", 0
s_f_place: db "ﾊﾞｼｮ:", 0
s_f_page: db "ﾍﾟｰｼﾞ:", 0
s_f_items: db "ｺｳﾓｸ:", 0
s_f_nothing: db "(ﾅﾆﾓ ｱﾘﾏｾﾝ)", 0
s_badlst: db "(ｲﾁﾗﾝｦ ﾖﾒﾏｾﾝ)", 0
s_st_check: db "PCﾌｫﾙﾀﾞ ｦ ﾁｪｯｸﾁｭｳ...", 0
s_st_load: db "PC ｶﾗ ﾖﾐｺﾝﾃﾞｲﾏｽ (", 0
s_st_sec: db " ﾋﾞｮｳ)", 0
s_e_none: db "PC ﾉ ERA Launcher ｶﾞ ｺﾀｴﾏｾﾝ", 0
s_e_none2: db "PC ﾉ ERA Launcher ｶﾞ ｺﾀｴﾏｾﾝ (RET:ﾓｳｲﾁﾄﾞ)", 0
s_e_req: db "AIRFS.REQ ｦ ｶｹﾏｾﾝ", 0
s_m_run: db "ｷﾄﾞｳ ｽﾙ", 0
s_m_copy: db "FDD ﾆ ｺﾋﾟｰ ｽﾙ", 0
s_m_fdd: db "FDD ﾆ ｶｷｺﾑ (ﾃﾞｨｽｸ ｲﾒｰｼﾞ)", 0
s_m_quit: db "ﾔﾒﾙ", 0
s_c_run: db "RUN", 0
s_c_copy: db "COPY", 0
s_c_fdd: db "FDD", 0
s_c_open: db "OPEN", 0
s_c_list: db "LIST", 0
s_c_list0: db "LIST -1", 0
s_c_up: db "UP", 0
s_r_wait: db "WAIT", 0
s_r_list: db "LIST", 0
s_r_run: db "RUN", 0
s_r_fdd: db "FDD", 0
s_r_err: db "ERR", 0
