"""Offline checks of waiting on a condition (experiments/desktop/until.py) with a painted stand-in window and a
scripted judge. Times are shortened; no desktop access."""
import asyncio
import json
import unittest

from test_vision import FakeDesk, FakeOverlay, FakeReader, Node, O
from PIL import Image
import until as U

FAST = dict(STILL_S=0.12, ASK_STILL_S=0.12, POLL_S=0.01, IDLE_S=0.01, RESTLESS_S=0.4, TREE_S=0.02, ASK_GAP_S=0.05, ASK_GAP_MAX_S=0.2,
            ASK_MOVING_S=0.15, STALL_S=0.2, APPEAR_S=0.05)
SIZE = (800, 600)
BLUE, RED = (0, 0, 255), (255, 0, 0)


class Desk(FakeDesk):
    """A window painted by the test: paint() at once, `script` as (seconds from the start of the wait, function)."""
    def __init__(self):
        super().__init__()
        self.img, self.at, self.extra = Image.new("RGB", SIZE, "white"), (100, 50), []

    def paint(self, color, box):
        self.img.paste(color, box)

    def capture(self, h=None):
        return self.img.copy(), self.frame_rect()

    def frame_rect(self):
        return (*self.at, self.at[0]+self.img.width, self.at[1]+self.img.height)

    def tops(self):
        return [self.hwnd]


class Until(unittest.TestCase):
    def setUp(self):
        self.held = False
        self.old = {k: getattr(U, k) for k in (*FAST, "alive", "minimised", "holding", "takes_over", "pointer")}
        for k, v in FAST.items():
            setattr(U, k, v)
        U.alive, U.minimised, U.holding, U.takes_over = (lambda h: True), (lambda h: False), (lambda: self.held), (lambda h: True)
        U.pointer = lambda: self.mouse
        self.fresh()

    def fresh(self):
        self.mouse, self.d = (0, 0), Desk()
        self.e = O.DeskEx(None, self.d, FakeOverlay())
        self.e.on = lambda fn, *args: asyncio.sleep(0, fn(*args))
        self.e.sparse = True
        self.asked = []

    def tearDown(self):
        for k, v in self.old.items():
            setattr(U, k, v)

    def wait(self, *script, stop=None, **a):
        async def go():
            loop = asyncio.get_running_loop()
            for at, fn in script:
                loop.call_later(at, fn)
            t = loop.time()
            got = await self.e.wait_until({"do": "wait", "max": 1, **a}, lambda: stop is not None and loop.time()-t > stop)
            self.took = loop.time()-t
            return got
        return asyncio.run(go())

    def dot(self, x=100, y=100, color=BLUE, n=40):
        return lambda: self.d.paint(color, (x, y, x+n, y+n))

    def replies(self, *says):
        says = list(says)

        async def judge(messages, think):
            self.asked.append(messages[0]["content"])
            r = says.pop(0) if says else "否"
            return dict(raw=r if "{" in r else json.dumps(dict(now="轮到白方", answer=r), ensure_ascii=False), usage=dict(prompt_tokens=9))
        self.e.judge = judge

    # ---------- change ----------
    def test_change_waits_until_it_stops(self):
        self.e._look()
        ok, note, end = self.wait((0.05, self.dot()), (0.13, self.dot(200)), (0.21, self.dot(300)), until="change")
        self.assertEqual((ok, end), (True, "met"))
        self.assertGreater(self.took, 0.32)   # 0.12 after the last of them
        self.assertIn("附图 2（窗口，现在的样子），和图 1 比", note)   # picture 1 is how it was: not sent again
        self.assertIn("图 2 上", note)

    def test_it_is_told_as_a_change_begins_and_goes_back(self):
        seen, white = [], (255, 255, 255)
        self.e.noticed = seen.append
        self.assertEqual(self.wait((0.05, self.dot()), (0.1, self.dot(color=white)), (0.2, self.dot(300)), until="change")[2], "met")
        self.assertEqual(seen, [True, False, True])

    def test_what_the_pointer_brings_about_is_no_change(self):
        row, canvas = Node("标准 计算器", (100, 150, 400, 200), "列表项目"), Node("画布", (100, 250, 900, 650))
        bar, light = (380, 100, 390, 400), (0, 100, 300, 150)
        def over(at):
            self.mouse = at
        def press():
            self.pressed = True
        def close():
            self.d.read = lambda: [canvas]
        for name, change, end, more in (
                ("a scroll bar", lambda c, b: self.d.paint(c, b), "timeout", {}),
                ("a row lights up beside it", lambda c, b: (over((200, 170)), self.d.paint(c, b), self.d.paint(c, light)), "timeout", {}),
                ("a row, the pointer never moved", lambda c, b: self.d.paint(c, light), "met", {}),
                ("a click", lambda c, b: (press(), self.d.paint(c, b)), "met", {}),
                ("the view changed too", lambda c, b: (close(), self.d.paint(c, b)), "met", {}),
                ("something else", lambda c, b: self.d.paint(c, (500, 300, 540, 340)), "met", {}),
                ("on a canvas", lambda c, b: (over((600, 400)), self.d.paint(c, (500, 300, 540, 340))), "met", {}),
                ("where the view tells little", lambda c, b: self.d.paint(c, b), "met", dict(sparse=True)),
                ("the box asked for", lambda c, b: self.d.paint(c, b), "met", dict(img=1, box=[0, 0, 800, 600]))):
            with self.subTest(name):
                self.fresh()
                self.pressed, seen, self.e.nodes, self.d.read = False, [], [row, canvas], lambda: [row, canvas]
                self.e.sparse, self.e.handled, self.e.noticed = more.pop("sparse", False), lambda: self.pressed, seen.append
                self.e._look(None, "high")
                got = self.wait((0.05, lambda: change(RED, bar)), until="change", max=0.5, **more)
                self.assertEqual((got[2], seen), (end, [True] if end == "met" and name != "the view changed too" else []))

    def test_a_bar_that_stays_does_not_hide_the_change_after_it(self):
        self.e.sparse, self.e.handled, self.d.read = False, lambda: False, lambda: []
        self.assertEqual(self.wait((0.05, lambda: self.d.paint(RED, (380, 100, 390, 400))), (0.4, self.dot()), until="change")[2], "met")
        self.assertGreater(self.took, 0.4)

    def test_text_is_read_only_where_the_view_tells_little(self):
        for sparse in (True, False):
            r = self.e.reader = FakeReader([dict(text="科学", box=[0, 0, 50, 10])])
            self.e.sparse = sparse
            _, note, end = self.wait((0.05, self.dot(100 if sparse else 300)), until="change")
            self.assertEqual((end, bool(r.sizes), "文字：科学" in note), ("met", sparse, sparse))
            self.assertIn("画面：变了约", note)

    def test_a_change_since_the_model_last_looked_counts(self):
        self.e._look()
        self.dot()()   # while the model was thinking
        self.assertEqual(self.wait(until="change")[2], "met")

    def test_what_comes_back_is_no_change(self):
        self.assertEqual(self.wait((0.05, self.dot()), (0.1, self.dot(color=(255, 255, 255))), until="change", max=0.4)[2], "timeout")

    def test_a_title_bar_is_not_watched_with_the_window(self):
        self.d.title_height = lambda: 30
        title = lambda: self.d.paint("gray", (0, 0, 800, 30))
        self.assertEqual(self.wait((0.05, title), until="change", max=0.4)[2], "timeout")
        self.assertFalse(asyncio.run(self.e.drifted()))
        self.assertEqual(self.wait((0.05, self.dot(100, 28)), until="change")[2], "met")   # from the bar into the window
        self.e._look()
        self.assertEqual(self.wait((0.05, self.dot(100, 0, n=20)), until="change", img=len(self.e.pics), box=[0, 0, 400, 30])[2], "met")

    def test_a_title_bar_asks_no_judge(self):
        self.d.title_height = lambda: 30
        self.replies("否", "否", "否")
        self.assertEqual(self.wait((0.05, lambda: self.d.paint("gray", (0, 0, 800, 30))), until="ask", ask="好了吗", max=0.5)[2], "timeout")
        self.assertEqual(len(self.asked), 1)

    def test_half_a_drag_is_not_done(self):
        def hold(v):
            self.held = v
        ok, note, end = self.wait((0.02, lambda: hold(True)), (0.05, self.dot()), (0.4, lambda: hold(False)), until="change")
        self.assertEqual(end, "met")
        self.assertGreater(self.took, 0.5)

    def test_never_still_is_told(self):
        flips = [(0.02*i, self.dot(color=(BLUE, RED)[i % 2])) for i in range(1, 45)]
        _, note, end = self.wait(*flips, until="change")
        self.assertEqual(end, "moving")
        self.assertIn("缩小 box", note)

    def test_an_unseen_picture_from_before_comes_along(self):
        _, note, end = self.wait((0.05, self.dot()), until="change")
        self.assertIn("附图 1（窗口，等之前的样子）。附图 2（窗口，现在的样子），和图 1 比", note)
        self.assertEqual(len(self.e.images), 2)
        self.assertEqual(self.e.shots[0][1].getpixel((120*1024//800, 120*1024//800)), (255, 255, 255))

    def test_an_action_nobody_looked_at_since_is_not_the_change(self):
        self.e.sparse = False
        self.e._look()
        self.dot()()
        asyncio.run(self.e.act({"do": "key", "keys": "down"}, []))
        self.assertEqual(self.wait(until="change", max=0.3)[2], "timeout")

    # ---------- box ----------
    def test_only_the_box_counts_and_the_window_may_move(self):
        self.e._look()   # 1024 wide for 800: the box is 100..300 in the window
        box = dict(img=1, box=[128, 128, 384, 384])
        self.assertEqual(self.wait((0.05, self.dot(500)), until="change", max=0.3, **box)[2], "timeout")

        def move():
            self.d.at = (300, 200)
        _, note, end = self.wait((0.05, move), (0.1, self.dot(150, 150)), until="change", **box)
        self.assertEqual(end, "met")
        rect, size, _ = self.e.pics[len(self.e.pics)]
        self.assertEqual(rect, (400, 300, 600, 500))
        self.assertIn(f"图 {len(self.e.pics)} 上 [{round(44*size[0]/200)}, ", note)   # 144: the changed cells start there

    def test_outside_the_box_stays_unseen_for_the_next_wait(self):
        self.e._look()
        self.wait((0.02, self.dot(500)), (0.05, self.dot(150, 150)), until="change", img=1, box=[128, 128, 384, 384])
        self.assertEqual(self.wait(until="change", max=0.3)[2], "met")   # the one at 500 was never told

    def test_bad_ones(self):
        self.e._look()
        for a in ({"until": "x"}, {"until": "text"}, {"until": "ask", "ask": " "}, {"until": "change", "max": 0},
                  {"until": "change", "max": True}, {"until": "change", "still": 99}, {"until": "ask", "ask": "好了吗"},
                  {"until": "change", "box": [0, 0, 5, 5]}, {"until": "change", "img": 1, "box": [0, 0, 5000, 5]},
                  {"until": "change", "img": 7, "box": [0, 0, 5, 5]}):
            self.assertEqual(self.wait(**a)[::2], (False, None), a)

    # ---------- window ----------
    def test_a_dialog_a_resize_and_closing_end_it(self):
        _, note, end = self.wait((0.05, lambda: setattr(self.d, "tops", lambda: [1, 2])), until="text", text="完成")
        self.assertEqual((end, self.e.want_shot), ("window", "mid"))
        self.d.tops = lambda: [1]
        self.assertEqual(self.wait((0.05, lambda: setattr(self.d, "img", Image.new("RGB", (700, 600)))), until="change")[2], "resized")
        U.alive = lambda h: False
        self.assertEqual(self.wait(until="change")[2], "closed")

    def test_minimised_is_waited_out(self):
        U.minimised = lambda h: True
        self.assertIn("最小化", self.wait(until="change", max=0.1)[1])

    def test_the_user_cuts_it(self):
        self.assertEqual(self.wait(until="change", stop=0.1)[2], "stopped")
        self.assertLess(self.took, 0.25)

    # ---------- password ----------
    def test_a_password_is_done_once_the_focus_leaves_it(self):
        at = {"in": True}
        self.d.in_password = lambda: at["in"]
        go = lambda v: lambda: at.update({"in": v})
        _, note, end = self.wait((0.05, self.dot()), (0.2, go(False)), until="password")   # what else changes does not count
        self.assertEqual(end, "met")
        self.assertGreater(self.took, 0.19)
        self.assertIn("已经离开密码框", note)
        at["in"] = True
        _, _, end = self.wait((0.05, go(None)), (0.2, go(True)), until="password", max=0.4)   # to a password manager and back
        self.assertEqual(end, "timeout")
        at["in"] = False
        self.assertEqual(self.wait(until="password")[2], "already")

    # ---------- text ----------
    def test_text_comes_and_goes(self):
        r = self.e.reader = FakeReader([dict(text="正在 安装", box=[0, 0, 50, 10])])

        def show(text):
            def f():
                r.lines = [dict(text=text, box=[0, 0, 50, 10])]
                self.dot(color=RED if "OK" in text else BLUE)()
            return f
        self.assertEqual(self.wait((0.1, show("安装OK")), until="text", text="安装ok")[2], "met")
        self.assertLess(len(r.sizes), 5)   # read when the pixels change, not every frame
        self.assertEqual(self.wait(until="text", text="安装OK")[2], "already")
        self.assertEqual(self.wait((0.1, show("")), until="gone", text="安装OK")[2], "met")
        self.assertEqual(self.wait(until="gone", text="安装OK")[2], "already")

    def test_any_of_several_texts(self):
        self.e.reader = FakeReader([dict(text="安装失败", box=[0, 0, 50, 10])])
        _, note, end = self.wait(until="text", text=["完成", "失败"])
        self.assertEqual(end, "already")
        self.assertIn("“失败”出现了", note)
        for bad in ([], ["完成", ""], [1]):
            self.assertFalse(self.wait(until="text", text=bad)[0])

    def test_it_moved_and_then_stood_still_without_the_text(self):
        self.assertEqual(self.wait((0.1, self.dot()), until="text", text="完成")[2], "stalled")
        self.assertEqual(self.wait(until="text", text="完成", max=0.5)[2], "timeout")   # nothing ever moved

    def test_text_from_the_tree_where_there_is_one(self):
        self.e.sparse = False
        self.e.tree_text = lambda: "按钮 完成"
        self.assertEqual(self.wait(until="text", text="完成")[2], "already")

    def test_no_reader(self):
        self.e.reader.broken = "missing"
        self.assertEqual(self.wait(until="text", text="完成")[2], "blind")

    # ---------- question ----------
    def test_a_question_is_asked_only_when_the_picture_changed(self):
        self.replies("否", "是")
        _, note, end = self.wait((0.3, self.dot()), until="ask", ask="轮到白方了吗")
        self.assertEqual((end, len(self.asked)), ("met", 2))
        self.assertIn("核对为是：轮到白方", note)
        content = self.asked[1]
        self.assertEqual([c["type"] for c in content], ["text", "image_url", "image_url", "text"])
        self.assertNotEqual(content[1], content[2])
        self.assertEqual(content[1], self.asked[0][1])   # before: always as the wait began
        self.assertEqual([(j["kind"], j["match"]) for j in self.e.judged], [("wait", False), ("wait", True)])

    def test_moving_all_the_time_is_asked_less_and_less(self):
        self.replies()
        flips = [(0.02*i, self.dot(color=(BLUE, RED)[i % 2])) for i in range(1, 50)]
        self.assertEqual(self.wait(*flips, until="ask", ask="放完了吗")[2], "timeout")
        self.assertLessEqual(len(self.asked), 6)

    def test_unclear_three_times_and_errors(self):
        self.replies("看不清", "乱写", "{}")
        self.assertEqual(self.wait(until="ask", ask="好了吗")[2], "unclear")

    def test_the_user_need_not_wait_for_the_judge(self):
        async def judge(messages, think):
            await asyncio.sleep(0.6)
            return dict(raw="")
        self.e.judge = judge
        self.assertEqual(self.wait(until="ask", ask="好了吗", stop=0.1)[2], "stopped")
        self.assertLess(self.took, 0.3)

    # ---------- after ----------
    def test_drifted(self):
        self.e._look()
        self.wait((0.05, self.dot(150, 150)), until="change", img=1, box=[128, 128, 384, 384])
        self.dot(500)()
        self.assertFalse(asyncio.run(self.e.drifted()))   # outside the box
        self.dot(150, 150, RED)()
        self.assertTrue(asyncio.run(self.e.drifted()))
        self.assertEqual(self.e.want_shot, "mid")


if __name__ == "__main__":
    unittest.main()
