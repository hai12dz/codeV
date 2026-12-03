# V Assist — chuột phải → chờ dao chém xong → mới bấm V

> **Game có anti-cheat (XIGNCODE…) hoặc bạn có source game?** Tool ngoài này sẽ bị chặn. Hãy dùng [Unity/](Unity/README.md): V chạy đúng frame nhát chém kết thúc, không cần đoán `delay_ms`, không có input giả.

Cùng kiến trúc với BhopAssist ở thư mục cha, chỉ khác việc nó làm. Build bằng `csc.exe` có sẵn trong Windows, không cần cài SDK.

| File | Là gì |
|---|---|
| `bin/VAssist.exe` | Tool **bên ngoài**: nghe chuột/phím bằng low-level hook, bấm V bằng `SendInput`. Không đọc/ghi bộ nhớ game, không inject DLL. |
| `bin/VTestbed.exe` | **Game thử**: mô phỏng nhát chém khoá hành động, để thử tool và nhìn thấy V đến sớm hay muộn trước khi vào game thật. |
| `bin/config.ini` | Cấu hình. Thông số chính là `delay_ms`, và `next_ms` nếu bật `chain`. |

```powershell
.\build.ps1
.\bin\VAssist.exe                 # chạy
.\bin\VAssist.exe --watch         # tìm tên exe của game
.\bin\VAssist.exe --probe 60 680  # game 60 fps, nhát chém 680 ms -> V có đến sớm không?
.\bin\VAssist.exe --selftest      # đo độ chính xác, bấm F24 (vô hại) thay cho V
.\bin\VAssist.exe --admin         # khi game chạy quyền Administrator
.\bin\VTestbed.exe
```

---

## 1. Nó làm gì

```
t = 0           bạn bấm chuột phải (tay thật)      -> dao bắt đầu chém
t = delay_ms    tool bấm V xuống                    -> lúc này dao đã chém xong
t = + hold_ms   tool nhả V
```

Mỗi cú click chuột phải sinh ra **đúng một** lần bấm V, trễ `delay_ms`. Không bao giờ bấm V ngay lúc click.

Khác với BhopAssist (bắn phím theo **nhịp lặp lại** khi bật), tool này là **một phát mỗi click**.

Muốn tool lo luôn cú chuột phải **kế tiếp** để khỏi phải spam chờ vòng chém xong: `chain = buffer`, xem mục 5.

Tool không biết dao chém xong lúc nào — nó không đọc game, chỉ đếm đồng hồ từ lúc bạn click. Vì vậy `delay_ms` là con số bạn phải tune, và tool cho tune ngay trong game (mục 3).

---

## 2. Vì sao phải chờ, và chờ thêm bao nhiêu

Trong lúc dao đang chém, game khoá hành động: V bấm vào lúc đó **bị nuốt mất** (hoặc cắt ngang nhát chém). Đó là lý do V phải đến *sau* khi nhát chém xong.

Nhưng "sau" ở đây là **theo đồng hồ của game**, và game chỉ nhìn đồng hồ qua từng frame. Tool đếm giờ chính xác tới 0.1 ms, nhưng game chỉ thấy cú click ở frame kế tiếp, và thấy V cũng ở frame kế tiếp. Đo thật bằng `--probe`:

```
> VAssist.exe --probe 60 680          (delay_ms = 700)

 2) Game thay V cach click bao lau?
    dung 700 ms (mo phong 20000 lan, frame time dao dong +-15 %):
       678..684 ms    #                           0.6 %
       684..690 ms    #####                       8.8 %
       690..696 ms    ############               22.0 %
       696..702 ms    #################          32.6 %
       702..708 ms    ############               23.5 %
       708..714 ms    ######                     11.3 %
       714..720 ms    #                           1.2 %
    => som nhat 681.3 ms, tre nhat 718.0 ms: sai so ~ +-1 frame.

 3) Neu nhat chem dai 680 ms:
    V den TRUOC khi chem xong :   0.0 %
    V den sau, tre trung binh :  19.4 ms
    => delay_ms an toan nho nhat: ~699 ms  (= chem + 19 ms, ~1.1 frame)
```

Hai điều rút ra:

- **`delay_ms` = thời gian chém + khoảng 1 frame.** Ở 60 fps là +17–19 ms. Đặt đúng bằng thời gian chém thì khoảng một nửa số lần V rơi vào frame cuối của nhát chém và bị nuốt.
- **Chỉnh từng bước nhỏ hơn 1 frame gần như không khác gì.** Game ở 60 fps không phân biệt được 700 ms với 705 ms. Bước mặc định 10 ms là vừa.

`hold_ms` cũng phải dài hơn 1 frame, vì cùng lý do như ở BhopAssist: game Unity đọc `Input.GetKey` một lần mỗi frame, bấm xuống rồi nhả gọn giữa hai frame là game không hề biết. Mặc định 50 ms an toàn tới 20 fps.

### Yếu tố bên ngoài: fps và những thứ khác

Đồng hồ của tool không phụ thuộc fps (lệch dưới 0.1 ms, đo bằng `--selftest`). Nhưng game chỉ nhìn input mỗi frame, nên **fps quyết định `delay_ms` phải dư bao nhiêu**. Ví dụ nhát chém 590 ms, `--probe` cho:

| fps game | `delay_ms` an toàn nhỏ nhất | Đặt 610 thì V đến sớm |
|---|---|---|
| 144 | chém + 8 ms | 0 % |
| 60 | chém + 18 ms | 0 % |
| 40 | chém + 28 ms | 2.8 % |
| 30 | chém + 36 ms | 8.8 % |

Tune `delay_ms` (và `next_ms`) **lúc fps thấp nhất** (trận đông, hiệu ứng nhiều), không phải lúc đứng một mình fps cao. Hoặc tune xong thì cộng thêm khoảng 1 frame ở fps thấp nhất của bạn. Thử con số của bạn: `VAssist.exe --probe <fps thấp nhất> <ms nhát chém>`.

| Yếu tố | Ảnh hưởng | Làm gì |
|---|---|---|
| fps tụt | V rơi vào frame cuối nhát chém, thỉnh thoảng bị nuốt | Như trên |
| Giật khung hình lớn (> 50 ms) | Cú bấm 50 ms có thể lọt giữa hai frame | Hiếm; tăng `hold_ms` nếu máy hay giật |
| Buff tốc độ đánh, đổi loại dao, game cập nhật | Nhát chém dài/ngắn đi, `delay_ms` không còn đúng | Tune lại cho từng dao |
| Ping (nếu game chờ server mới khoá/gỡ khoá) | Nhát chém bắt đầu trễ theo ping, V thành sớm | Ping cao mà V hỏng thì cộng thêm ms |
| Windows tiết kiệm điện khi tool chạy nền | Hẹn giờ thô đi, V trễ thêm vài ms | Tool tự xin tắt cho mình lúc mở, kèm ưu tiên AboveNormal (dòng `chay nen` ở banner) |

---

## 3. Tìm `delay_ms` — tune ngay trong game

Không cần thoát game để sửa config:

| Phím | Việc |
|---|---|
| `NUMPLUS` (dấu + bàn phím số) | `delay_ms` + 10 ms. Giữ phím thì nó chạy liên tục. |
| `NUMMINUS` (dấu −) | `delay_ms` − 10 ms |

Mỗi lần chỉnh, tool in số mới ra console, đổi tiêu đề cửa sổ, và **ghi luôn vào dòng `delay_ms` trong `config.ini`** — lần sau mở lên vẫn là số đó (tắt bằng `save_tuning = false`).

Cách tìm nhanh nhất:

1. Bắt đầu từ mặc định 700 ms (dư, nhưng chắc chắn ăn).
2. Chém thử, bấm `NUMMINUS` dần cho tới khi **thỉnh thoảng hỏng**.
3. Bấm `NUMPLUS` lại 2 nấc. Đó là số của bạn.

Đặt `delay_step_ms` ≈ 1 frame ở fps của bạn (60 fps → 15, 144 fps → 7, 200 fps → 5): bước to hơn 1 frame thì không chạm được điểm tối ưu, nhỏ hơn thì game không phân biệt được. Ranh giới rất hẹp: ở 200 fps, đặt đúng bằng khoảnh khắc dao trúng thì 53 % lần V cắt mất sát thương, +3 ms còn 9.6 %, +6 ms là 0 %.

"Hỏng" có hai kiểu, và kiểu thứ hai dễ bị bỏ qua:

- **V không ra:** game nuốt V vì nhát chém chưa xong. Dễ thấy.
- **V vẫn ra nhưng cắt ngang nhát chém trước khi lưỡi dao trúng:** nhát chém lúc chết lúc không. Nếu game này cho V cắt ngang nhát chém thì phải tune theo kiểu này: chém một mục tiêu đứng yên, 10 lần phải chết cả 10. Chỉ nhìn V có ra hay không thì sẽ hạ `delay_ms` quá tay.

**Tune ở tầm xa nhất dao còn với tới, không phải đứng sát.** Đứng gần thì lưỡi dao chạm mục tiêu ngay đầu nhát vung (trúng sớm). Đứng xa thì chỉ mũi dao ở cuối nhát vung mới với tới (trúng muộn), nên V dễ cắt mất. `delay_ms` tune ở tầm xa đúng cho mọi tầm gần hơn; tune ở gần thì ra xa sẽ lúc chết lúc không. Tìm tầm xa nhất bằng cách `F8` tắt tool, lùi tới khi bắt đầu trượt, rồi tiến lên một bước.

So sánh nhanh: `F8` tắt tool rồi chém đơn vài lần. Tắt tool mà chết đều, bật tool lên lại lúc chết lúc không, thì `delay_ms` đang quá ngắn. Tắt tool mà vẫn lúc chết lúc không thì do game (trúng đầu/thân, tầm với, ping, giáp), không phải do tool.

Laptop không có bàn phím số thì đổi `delay_up_key` / `delay_down_key` sang `PAGEUP` / `PAGEDOWN` hoặc `F9` / `F10`.

---

## 4. Quy trình cho game thật

**Bước 1 — tên exe.** `VAssist.exe --watch`, alt-tab sang game. Config đi kèm đã điền sẵn `SSJJ_BattleClient_Unity` (lấy từ config của BhopAssist), dòng `khop : CO` là đúng.

**Bước 2 — thử trên testbed.** Mở `VTestbed.exe` và `VAssist.exe`, click chuột phải vào cửa sổ testbed. Phải thấy chữ **ĂN** màu xanh và dòng `click -> V 700.x ms`. Thấy **KHONG CO V** thì tool chưa bắn vào được (xem mục 9).

**Bước 3 — vào game, tune** như mục 3.

**Bước 4 — quyền.** Nếu `--watch` báo "KHONG doc duoc", game chạy quyền Administrator. Khi đó Windows chặn **cả hai chiều**, im lặng: hook không nghe được chuột phải trong game, và `SendInput` bị từ chối. Chạy `VAssist.exe --admin`.

---

## 5. Chém tiếp, click lại giữa chừng, giữ chuột

### `chain` — chém tiếp mà không cần spam

Với `chain = off`, tool chỉ lo V. Cú chuột phải kế tiếp là việc của bạn, mà bạn không nhìn thấy lúc nào nhát chém + V xong, nên phải spam. Spam tốn hai thứ:

- Mỗi vòng mất thêm trung bình nửa khoảng cách giữa hai cú spam.
- Nếu V có animation riêng (game chưa nhận chuột phải ngay sau V), cú spam rơi vào lúc đó bị **game** bỏ qua, nhưng **tool** vẫn tính là click mới. Vậy là V của vòng sau đến **sớm** và bị nuốt. Testbed tái hiện được: đặt khoá V (`LEFT`/`RIGHT`) lớn hơn 0, `chain = off`, rồi spam.

`chain = buffer` giao cú click kế tiếp cho tool:

```
t = 0                      bạn click (đi thẳng vào game)     -> chém
t = 0 .. hết vòng          bạn click thêm: tool NHỚ lại       (vào game ngay hay không: click_through)
t = delay_ms               tool bấm V
t = delay_ms + next_ms     tool tự click chuột phải          -> chém tiếp, vòng mới
                           (chỉ khi bạn đã click trong vòng vừa rồi)
```

- Click **một lần**, lúc nào cũng được, trong khi đang chém hay chờ V. Spam vẫn chạy, chỉ là không cần nữa.
- Mốc V của vòng sau tính từ cú click **của tool**, nên không bao giờ lệch như khi spam.
- Trong vòng không click gì thì hết vòng là dừng, như cũ.
- **`click_through`** quyết định cú chuột phải bạn bấm trong lúc vòng chạy có vào game ngay không:

  | | `true` (mặc định) | `false` |
  |---|---|---|
  | Click | Vào game ngay (game đang chém thì bỏ qua), tool click lại đúng mốc | Tool nuốt, tới mốc click thay |
  | **Giữ** | **Game thấy giữ ngay lập tức** | Chỉ tới game ở mốc `V + next_ms`, rồi tool giữ theo tới khi bạn nhả |
  | Dùng khi | Muốn giữ chuột phải nhạy ngay | Thấy click thứ hai làm hỏng nhát đang chém (game bắt đầu lại / cắt ngang khi nhận thêm chuột phải) |

  Nhấn lúc rảnh thì cả hai kiểu đều vào thẳng game.

**Nhát mở đầu và nhát nối chờ V khác nhau** (`delay_first_ms`). Nhát do chính bạn click (nhát mở đầu) thường cần lâu hơn mới trúng so với nhát do tool click chém tiếp: bắt đầu từ tư thế đứng yên, và lúc đó bạn thường còn đứng xa, trong khi nhát trước đã kéo bạn lại gần. Một `delay_ms` chung thì hoặc nhát đầu bị V cắt mất dame, hoặc mọi nhát nối chậm vô ích. Nên:

- `delay_first_ms`: nhát **bạn** click. Tune bằng `NUM9` (+) / `NUM6` (−).
- `delay_ms`: nhát **tool** click chém tiếp. Tune bằng `NUMPLUS` / `NUMMINUS`.
- `delay_first_ms = 0` thì dùng chung `delay_ms`. `chain = off` thì chỉ có `delay_ms`.

Console ghi `[nhat dau: delay_first_ms]` hay `[nhat noi: delay_ms]` sau mỗi V, để biết đang tune cái nào.

`chain = hold` thêm một điều: **giữ** chuột phải là chém liên tục, buông tay thì xong vòng đang chạy rồi dừng. Ở chế độ này game chỉ thấy click của tool, kể cả cú đầu.

**AUTO** (`auto_key = F`). Ấn F là tool tự làm cả vòng: click phải → V → click phải → V… liên tục, không cần bấm tay. Nhát đầu dùng `delay_first_ms`, các nhát sau dùng `delay_ms` + `next_ms` như chém tiếp thường (cần `chain = buffer` hoặc `hold`). Tiêu đề cửa sổ hiện `[AUTO]` khi đang chạy.

- `auto_mode = toggle` (mặc định): ấn F để bật, ấn lại để tắt. Tắt thì xong vòng đang chạy là dừng.
- `auto_mode = hold`: giữ F thì chạy, buông là dừng sau vòng đang chạy.
- **Giữ chuột phải lúc AUTO đang chạy = như không có tool.** Chuột phải vào game ngay, game nhận đúng cú giữ của bạn. Còn giữ thì tool không bấm V, không click; nhát AUTO đang chém dở lúc bạn nhấn cũng bỏ V, vì V sẽ cắt ngang cú giữ. Buông ra là AUTO chạy tiếp ngay: tool click lại sau `hold_ms` (10 ms = 2 frame ở 200 fps), nhát đó tính là nhát đầu (`delay_first_ms`). 10 ms là vừa đủ để game thấy bạn đã nhả; nhấn lại sát hơn thì lần nhả và lần nhấn rơi vào cùng một frame, game thấy chuột phải giữ liền một mạch và bỏ qua cú click. Click nhanh cũng vào game ngay; click rơi đúng lúc tool sắp V hoặc sắp click thì tool nhường y như khi giữ, buông là chạy tiếp.
- Tự tắt khi: tắt tool (`F8`), rời cửa sổ game, con trỏ ra ngoài cửa sổ game. Quay lại game không tự chạy tiếp.
- F bị nuốt khi tool BẬT, nên việc F vốn làm trong game không ra; `F8` tắt tool khi cần.

**Một phím = chuột phải** (`trigger_button`, mặc định `NONE`). Khi tool BẬT và đang ở trong game, ấn F y như click chuột phải, giữ F y như giữ chuột phải: tool bấm chuột phải cho game thay bạn, và mọi thứ chạy đúng như chuột phải thật (V tự động, nhớ chém tiếp, `click_through`, giữ). Chuột phải thật vẫn dùng song song được. F bị nuốt nên việc F vốn làm trong game (nhặt đồ, tương tác...) không ra khi tool BẬT; cần thì `F8` tắt tool. `NONE` = tắt.

**Chuột trái = gõ phím V** (`v_button = MOUSE1`). Khi tool BẬT và đang ở trong game, click chuột trái y như bạn gõ V trên bàn phím: game nhận V ngay lúc bạn nhấn, không nhận chuột trái. Mỗi lần nhấn là một cú chạm V: V xuống ngay, tự nhả sau đúng `v_button_ms` (mặc định 40, riêng, không dính `hold_ms`). Giữ chuột trái lâu cũng chỉ ra một V. Spam chuột trái là spam V: hai click cách nhau từ `v_button_ms` trở lên ra hai V riêng. Console in `MOUSE1 -> V (cach lan V truoc .. ms)` mỗi lần, nên thấy được tool có gửi hay không.

Nếu game có **thời gian hồi cho V** (vừa V xong, kể cả V tự động, thì V tiếp theo bị bỏ qua một lúc), click trái cũng bị y như vậy, giống hệt gõ phím V tay. Thử bằng phím V thật cùng nhịp để biết.

**Hai V tách biệt hoàn toàn:** V tự động là V tool bấm sau mỗi nhát chém phải; V chuột trái (hay phím V thật) là V bạn chủ động bấm. Bạn bấm V lúc nào cũng không làm đổi lịch V tự động, không hủy chém tiếp, không đụng vào gì của tool. Nhấn đúng lúc V tự động đang giữ thì hai cú gộp thành một lần bấm (game không phân biệt được hai lần nhấn cùng một phím cùng lúc).

Lưu ý: tool BẬT thì chuột trái **không bắn, không chém nhẹ, không click được menu** trong game. Cầm súng hay mở menu thì tắt tool (`F8`), hoặc đặt `arm_keys` / `disarm_keys` (mục 6) cho tool tự tắt khi đổi súng. Tool tắt hoặc đang ở cửa sổ khác thì chuột trái bình thường. Không muốn đổi nút thì `v_button = NONE`.

**`next_ms`** là khoảng từ lúc tool bấm V tới lúc tool click chém tiếp. Một vòng chém → chém = `delay_ms + next_ms`. Tune ngay trong game như `delay_ms`:

| Phím | Việc |
|---|---|
| `NUMSTAR` (`*` bàn phím số) | `next_ms` + 10 ms |
| `NUMSLASH` (`/`) | `next_ms` − 10 ms |

Giảm dần tới khi **thỉnh thoảng** không chém tiếp được (V đến mà không có nhát chém nào, gọi là "V lẻ"), rồi tăng lại 2 nấc.

Lưu ý:

- `hold`, hoặc `buffer` với `click_through = false`: trong lúc vòng chạy tool **nuốt** chuột phải của bạn. Cầm súng thì tắt tool (`F8` / `arm_keys`), không thì ngắm bị nuốt.
- Click của tool rơi vào cửa sổ **dưới con trỏ**. Game FPS khoá con trỏ trong cửa sổ nên luôn đúng; con trỏ đang ở ngoài cửa sổ game thì tool không click và in `huy chem tiep`.
- Cần hook (mặc định). Nếu tool phải đọc chuột bằng polling, nó tự tắt chain và báo ra.

### `reclick` — click chuột phải lần nữa trong lúc V đang chờ

Chỉ có tác dụng khi `chain = off`. Bật chain thì click trong vòng luôn bị nuốt và nhớ cho cú chém tiếp.

| Giá trị | V đến lúc nào | Khi nào dùng |
|---|---|---|
| `restart` *(mặc định)* | `delay_ms` sau click **cuối cùng** | An toàn nhất: dù bạn click đôi, click ba, V không bao giờ đến sớm. Đổi lại, có thể đến muộn hơn cần thiết. |
| `ignore` | `delay_ms` sau click **đầu tiên** | Nhanh hơn, nếu game **bỏ qua** click trong lúc dao đang chém (phần lớn game đều vậy). |

Testbed mô phỏng đúng kiểu "game bỏ qua click khi đang chém", nên bạn thấy được khác biệt: click đôi với `restart` thì V trễ thêm đúng khoảng cách giữa hai click.

### `start_from` — đếm giờ từ lúc nào

- `down` *(mặc định)*: từ lúc **nhấn** chuột phải. Hợp với game chém ngay khi nhấn.
- `up`: từ lúc **nhả** chuột phải. Dùng nếu bạn hay **giữ** chuột phải cho dao chém liên tục — V chỉ đến sau khi buông tay.

---

## 6. Chuột phải cũng là ngắm súng

Cầm súng, chuột phải là ngắm. Tool vẫn bấm V sau mỗi lần ngắm, vì nó không biết bạn đang cầm gì.

- **`toggle_key = F8`** — bấm để BẬT/TẮT. Trạng thái hiện ở tiêu đề cửa sổ: `[BAT]` / `[tat]`. Tắt trong lúc V đang chờ thì V đó bị huỷ luôn.
- **Tự động theo phím đổi vũ khí** (mặc định tắt):

  ```ini
  arm_keys    = 3          # dao ở phím 3 -> bấm 3 là BẬT
  disarm_keys = 1, 2, 4, 5 # đổi sang súng/lựu -> TẮT
  ```

  Chỉ tính khi đang ở trong game: gõ "2" trong Discord không tắt tool. Hạn chế: đổi vũ khí bằng **lăn chuột** hoặc **Q** (vũ khí trước) thì tool không biết.

---

## 7. Những chỗ dễ sai mà code đã xử lý

- **Click ở cửa sổ khác** (Discord, desktop) không sinh ra V. **Alt-tab ra trong lúc V đang chờ** thì V bị huỷ, không bấm vào cửa sổ khác.
- **Biên dịch sẵn (JIT) các hàm trên đường bắn lúc khởi động.** Lần gọi đầu của một hàm .NET tốn 1–2 ms để biên dịch; không làm thì V đầu tiên, cú chém tiếp đầu tiên sau khi mở tool trễ thêm chừng đó.
- **Thread hook không bao giờ ghi console.** Console bị treo khi bạn bôi đen chữ trong cửa sổ console, mà hook treo quá ~300 ms là Windows gỡ hook ra. Mọi dòng log và việc ghi config đi qua hàng đợi, một thread riêng làm.
- **Hook chuột bỏ qua `WM_MOUSEMOVE` ngay từ mã message**, không đọc struct, không cấp phát. Chuột gaming báo vị trí 1000 lần/giây; hook chậm là chuột trong game trễ theo.
- **Lọc auto-repeat** của bàn phím: giữ `F8` không làm tool bật/tắt liên tục.
- **Thoát an toàn:** F12 hay Ctrl+C trong lúc đang giữ V → gỡ hook trước, chờ thread bắn nhả V ra rồi mới thoát. Process chết giữa chừng thì V kẹt ở trạng thái đang giữ.
- **Chữ ký riêng** trong `dwExtraInfo`, khác BhopAssist — chạy hai tool cùng lúc vẫn phân biệt được input của nhau. Click chém tiếp của chain cũng mang chữ ký này, nên tool không tự kích hoạt chính nó.
- **Chain: lần nhả luôn theo lần nhấn.** Nhấn bị nuốt thì nhả cũng bị nuốt; nhấn đã vào game thì nhả cũng vào game. Game không bao giờ thấy một lần nhả lẻ loi.
- **V có hai người bấm (tool và bạn qua `v_button`) mà không giẫm nhau.** V chỉ được nhấn xuống khi chưa ai giữ, chỉ được nhả khi không còn ai giữ. Nhờ vậy cú chạm V của bạn không cắt ngắn V của tool xuống dưới 1 frame, và ngược lại.
- **Tool không bao giờ nhả chuột phải khi tay bạn đang giữ.** Bạn nhấn đúng lúc tool đang giữ chuột phải của cú click chém tiếp (`hold_ms`) thì tool không nhả nữa, vì nhả lúc đó là game thấy nhả trong khi tay bạn còn giữ. Bạn nhả thì game thấy nhả.
- **Chuột phải tool giữ theo bạn không bao giờ kẹt.** Mọi lần nhả đi qua một chỗ, gọi lần hai không làm gì. Bạn nhả đúng lúc tool đang nhấn xuống thì thread bắn nhả sau khi nhấn xong, không bao giờ nhả trước khi nhấn. Hook lỡ mất lần nhả (UAC, khoá màn hình) thì lần nhấn kế tiếp nhả ra trước; thoát (`F12`, Ctrl+C) cũng nhả.
- **`v_button`: cú chạm V tự nhả sau `hold_ms`**, không phụ thuộc lúc bạn nhả nút, nên V không bao giờ bị kẹt kể cả khi tắt tool hay alt-tab giữa chừng. Lần nhả nút luôn theo lần nhấn: nhấn đã bị nuốt thì nhả cũng bị nuốt.
- **V của tool và V của `v_button` đều mang chữ ký**, nên hook không bao giờ tưởng đó là click hay phím của bạn.
- **Tool chỉ nuốt nút (chuột phải trong vòng, `v_button`) khi cửa sổ game đang ở trước.** Hook so pid cửa sổ với pid game đã xác nhận, không hỏi tên process (chậm). Alt-tab sang Discord giữa vòng thì chuột phải ở Discord vẫn bình thường.

`--selftest` chạy đúng thread bắn và bộ lịch thật, chỉ thay click bằng lệnh gọi trực tiếp, V bằng F24, và cú click chém tiếp của chain bằng F23:

```
 [1] 6 click don, cach nhau ngau nhien
     F24 sau click : tb 700.00 ms   sd 0.00   min 700.00   max 700.01   (dat 700)
     giu F24       : tb 50.00 ms   min 50.00   max 50.01   (dat 50)
 [2] click lai sau 350 ms, reclick = restart
     ban 1 lan, +700.00 ms sau click THU HAI  -> DUNG
 [2] click lai sau 350 ms, reclick = ignore
     ban 1 lan, +700.00 ms sau click DAU TIEN  -> DUNG
 [3] tat tool trong luc V dang cho
     khong ban gi  -> DUNG
 [4] doi delay_ms 700 -> 730 trong luc dang cho (tune nong)
     ban o +730.00 ms  -> DUNG, theo so moi
 [5] chain = buffer, next_ms = 200: click, roi click them 1 lan luc dang chem
     V +700.00 -> tool click +200.00 sau V -> V +700.00 -> het vong  -> DUNG
 [6] chain = hold: giu 2250 ms (2.5 vong) roi buong
     tool click ngay (+0.03 ms), 3 vong x 900 ms, buong -> xong vong dang chay thi dung  -> DUNG
 [7] tat tool sau V, truoc moc chem tiep
     V 1 lan, tool khong click  -> DUNG
 [8] v_button = MOUSE1 -> V, chain = buffer
     tool TAT: MOUSE1 de qua | tool BAT: MOUSE1 bi nuot, game nhan V
     click 5 ms -> V cham 40.3 ms | giu nut 120 ms -> van mot V cham 40.5 ms (v_button_ms 40)
     2 click cach 60 ms -> 2 lan V rieng, nha 19.7 ms roi moi xuong lai
     bam giua nhat chem / sau V cua tool: V ra ngay; V tu dong van +600.00, van chem tiep +50.00 sau V (tach biet)  -> DUNG
 [9] chain = hold: dang giu MOUSE2 thi bam MOUSE1
     V tay ra ngay, chuoi van 3 vong / 3 V tu dong nhu khong co gi (tach biet)  -> DUNG
 [10] chain = buffer: hai click MOUSE2 sat nhau, roi giu qua moc chem tiep
     click thu hai bi nuot (nhat dau khong bi cat) | giu -> tool nhan va giu 151 ms, nha cung luc ban (+0.57 ms) | nha ngay sau moc -> tool van giu 35.2 ms | chi click -> click 20.8 ms  -> DUNG
 [11] delay_first_ms = 650, delay_ms = 600: click roi click them 1 lan
     nhat ban click: V +650.00 | nhat tool click: V +600.00  -> DUNG
 [12] chain = buffer, click_through = true: click roi GIU MOUSE2 ngay
     giu -> vao game ngay (khong nuot), tool khong chen click | chi click -> vao game ngay, tool click lai dung moc, 10.4 ms  -> DUNG
 [13] trigger_button = F (thu) -> MOUSE2
     tool TAT: F de qua | tool BAT: F bi nuot, tool bam MOUSE2 thay (2 lan xuong/nha) | V +510.00, F them luc chem -> van chem tiep  -> DUNG
 [14] auto_key = F: tu MOUSE2 -> V -> MOUSE2...
     toggle: an -> tool click ngay (+0.02 ms), 2.5 vong sau an lai -> xong vong do dung (3 vong) | hold: giu 2.5 vong -> 3 vong  -> DUNG
 [15] AUTO dang chay + MOUSE2 that: nhu khong co tool
     click nhanh -> AUTO van V +550.00 | giu truoc V: bo V, khong click | giu sau V: khong click | nhan luc tool dang click: tool khong nha | buong -> tool click ngay +10.00 (hold_ms), V +550.00 (nhat dau) | khong nuot  -> DUNG
```

Sai số của tool dưới 1 ms. Sai số còn lại (±1 frame) nằm ở game, xem mục 2.

---

## 8. Testbed

Mở `VTestbed.exe`, click chuột phải vào cửa sổ:

- Thanh cam = dao đang chém. V rơi vào vùng cam là **SỚM** (đỏ, bị nuốt). V sau vạch cam là **ĂN** (xanh), kèm số ms trễ.
- `UP` / `DOWN` chỉnh độ dài nhát chém ±10 ms (`PGUP` / `PGDN` ±50) cho giống dao trong game.
- `LEFT` / `RIGHT` chỉnh **khoá V** ±10 ms: V ăn rồi thì V chạy animation riêng, chuột phải trong lúc đó bị bỏ qua (vùng tím). Đây là cái `next_ms` phải vượt qua. Đặt `next_ms` ngắn hơn khoá V sẽ thấy "V lẻ"; dòng `chem tiep` cho biết mỗi nhát mới vào trễ bao nhiêu so với lúc hết khoá V.
- `F5` chuyển LATCH ↔ POLL, `F7` đổi fps. Ở POLL, click và V chỉ được thấy ở frame kế tiếp (vạch nhỏ dưới thanh) — đúng cái sai số ±1 frame ở mục 2. Đặt `hold_ms = 5` trong config rồi thử, bạn sẽ thấy **BỎ SÓT**.
- Tự bấm V bằng tay cũng được, để so tay bạn với tool.

---

## 9. Chạy cùng BhopAssist

Hai tool không giẫm chân nhau:

| | BhopAssist | VAssist |
|---|---|---|
| Kích hoạt | `SPACE` (toggle) | chuột phải |
| Bắn ra | lăn chuột / SPACE | V |
| Bật/tắt | `SPACE` | `F8` |
| Thoát | `F12` | `F12` — một phím tắt cả hai |

---

## 10. Tham số

| Thông số | Ý nghĩa |
|---|---|
| `trigger_key` | Nút bắt đầu đếm giờ. `MOUSE2` = chuột phải. Nhận `MOUSE1..5` hoặc phím. |
| `trigger_button` | Phím này = `trigger_key` khi tool BẬT (vd `F` = chuột phải): nhấn = click, giữ = giữ. `NONE` = tắt. Mục 5. |
| `auto_key`, `auto_mode` | Phím AUTO: tool tự chém → V → chém… `toggle` = ấn bật/ấn tắt, `hold` = giữ thì chạy. Giữ chuột phải lúc AUTO = như không có tool, buông là chạy tiếp. `NONE` = tắt. Mục 5. |
| `start_from` | `down` = từ lúc nhấn, `up` = từ lúc nhả. Mục 5. |
| `delay_ms` | **Thông số chính.** Chờ bao lâu rồi mới bấm V. = thời gian chém + ~1 frame. |
| `click_through` | `buffer`: `true` = chuột phải trong lúc vòng chạy vào game ngay (giữ là giữ ngay); `false` = tool nuốt tới mốc chém tiếp. Mục 5. |
| `delay_first_ms` | `chain` bật: chờ bao lâu rồi bấm V cho nhát **bạn** click (mở đầu). `0` = dùng `delay_ms`. `NUM9` / `NUM6`. Mục 5. |
| `reclick` | `restart` / `ignore`. Chỉ khi `chain = off`. Mục 5. |
| `chain` | `off` / `buffer` / `hold`: ai lo cú click chém tiếp. Mục 5. |
| `next_ms` | Từ lúc bấm V tới lúc tool click chém tiếp. = khoá của V + ~1 frame. |
| `next_up_key`, `next_down_key` | Tune nóng `next_ms`. Mặc định `NUMSTAR` / `NUMSLASH`. |
| `v_button` | Nút này = gõ phím V khi tool BẬT (vd `MOUSE1` = chuột trái), tách biệt với V tự động. `NONE` = không đổi. Mục 5. |
| `v_button_ms` | Mỗi cú V của `v_button` dài bao lâu. Mặc định 40. |
| `emit_key` | Phím bấm ra. Mặc định `V`. |
| `hold_ms` | Giữ V bao lâu. Phải > 1 frame. Mặc định 50. Cũng là độ dài cú click chuột phải của tool, và khe từ lúc bạn buông chuột phải tới lúc AUTO click lại. |
| `press_count`, `press_gap_ms` | Bấm V mấy lần, nghỉ giữa các lần. Khoảng nghỉ cũng phải > 1 frame. |
| `send_mode` | `scancode` / `vk` / `both`. Thử lần lượt nếu game không nhận V. |
| `toggle_key`, `start_armed` | Phím bật/tắt, và trạng thái lúc mở tool. |
| `arm_keys`, `disarm_keys` | Tự bật/tắt theo phím đổi vũ khí. Mục 6. |
| `panic_key` | Thoát ngay, nhả hết phím. |
| `delay_up_key`, `delay_down_key`, `delay_step_ms`, `save_tuning` | Tune nóng. Mục 3. |
| `game_fps` | Fps **thấp nhất** trong game. Chỉ dùng để cảnh báo và làm mặc định cho `--probe`. |
| `target_process`, `require_focus` | Chốt an toàn: chỉ bấm V khi cửa sổ game đang focus. |
| `trigger_source` | `auto` = hook, tự rơi về `GetAsyncKeyState` nếu hook bị từ chối. |
| `accept_injected` | `true` = tin cả click do phần mềm sinh ra (vd phần mềm chuột remap nút). |

---

## 11. Khi V không ăn

| Triệu chứng | Nguyên nhân | Xử lý |
|---|---|---|
| Click trong game mà console không in dòng nào | Game chạy Administrator: Windows không cho tool nghe chuột trong cửa sổ đó (và cũng chặn `SendInput`) | `VAssist.exe --admin` |
| Console báo `SendInput bi UIPI chan (error 5)` | Như trên | `--admin` |
| In `bo qua click: dang focus '...'` | `target_process` sai tên | `--watch`, chép lại tên |
| In `V +700.0 ms` đều đặn, V **thỉnh thoảng** không ăn | `delay_ms` sát quá, rơi vào frame cuối nhát chém | `NUMPLUS` 2 nấc (+1 frame) |
| In `V +700.0 ms` đều đặn, V **không bao giờ** ăn | `delay_ms` ngắn hơn nhát chém, hoặc game cần giữ V lâu hơn | Tăng `delay_ms` mạnh tay (1000) cho chắc ăn rồi hạ dần; thử `hold_ms = 80` |
| Vẫn không | Game đọc scancode hay virtual-key? | `send_mode = scancode` → `vk` → `both` |
| Click 2 lần: **nhát đầu mất dame**, nhát sau (tool click) thì ăn | Nhát mở đầu cần lâu hơn nhát nối; một `delay_ms` chung quá ngắn cho nhát đầu | Đặt `delay_first_ms` (vd 650) rồi `NUM6` hạ dần, giữ `delay_ms` cho nhát nối |
| V vẫn ra đều, nhưng **nhát chém lúc chết lúc không** (click đơn) | V cắt ngang nhát chém trước khi lưỡi dao trúng: `delay_ms` quá ngắn | `F8` tắt tool so sánh. Tắt mà chết đều thì `NUMPLUS` tăng tới khi 10/10 lần chết, cộng thêm 1–2 nấc |
| `chain` bật, in `chem tiep: tool click` nhưng **thỉnh thoảng** không chém tiếp, V đến lẻ | Click của tool rơi vào lúc V còn chạy, game bỏ qua | `NUMSTAR` tăng `next_ms` 2 nấc |
| `chain` bật, **không bao giờ** chém tiếp dù `next_ms` đã rất dài | Game bỏ qua click chuột do phần mềm sinh ra | Tool ngoài không qua được → `chain = off` |
| In `huy chem tiep: con tro chuot dang o ngoai cua so game` | Con trỏ không nằm trên cửa sổ game, click sẽ rơi chỗ khác | Chơi fullscreen, hoặc giữ con trỏ trong cửa sổ game |
| `v_button = MOUSE1`, tool BẬT mà click trái nhân vật **vẫn chém nhẹ** (thêm cả V) | Game đọc chuột ở tầng hook không chặn được, nên thấy cả chuột trái | Dùng nút chuột bên mà game không gán gì: `v_button = MOUSE4` (hoặc `MOUSE5`) |
| Click trái mà V lúc ra lúc không | Console có in `MOUSE1 -> V` mỗi lần mà game vẫn không nhận: game đang chém, hoặc V còn thời gian hồi (vừa V xong, kể cả V tự động). Gõ phím V tay cùng nhịp cũng y vậy | Do game. Tăng `v_button_ms` (50–60) nếu nghi game đọc phím chậm |
| Console in `MOUSE1 -> V: V dang duoc giu ... gop` | Click khi V trước chưa nhả (click quá nhanh, hoặc trùng V tự động) | Hạ `v_button_ms` nếu click rất nhanh |

> Game online coi macro là gian lận. Tool này không che giấu gì cả — dùng ở đâu là tự chịu rủi ro khoá tài khoản.
