"""A user who does what the pages of the guided procedure say, on the simulated printer, and nothing else."""

import time

TURN = 0.32  # Seconds: a press that comes sooner than this after a new page is ignored


class Walker:
    """Reads a page, does with his hands what it asks and presses «Prosegui»."""

    def __init__(self, window, printer, answers=None, picture=None):
        """`answers`: for each step the names of the answers to press, one for each time the page is seen. `picture`: called on
        every new page with its number and its step."""
        self.window = window
        self.printer = printer
        self.answers = {}
        self.answer(**(answers or {}))
        self.picture = picture
        self.pages = []  # As they have been seen, one after the other
        self.acts = {}   # For each step, what the user does with his hands in place of what he usually does

    def answer(self, **answers):
        for step, names in answers.items():
            self.answers.setdefault(step, []).extend(names if isinstance(names, (list, tuple)) else [names])

    @property
    def steps(self):
        return [page["step"] for page in self.pages]

    def look(self):
        page = self.window.state()["wizard"]
        if page is None:
            raise AssertionError(f"la procedura guidata è chiusa, dopo {self.steps[-3:]}")
        return page

    def wait_until(self, condition, timeout=60, what=""):
        end = time.time() + timeout
        page = self.look()
        while not condition(page):
            if time.time() > end:
                raise TimeoutError(f"attesa scaduta ({what}): {page}")
            time.sleep(0.05)
            page = self.look()
        return page

    def arrive(self, *steps, timeout=60):
        """Waits for one of these steps to be the one shown."""
        page = self.wait_until(lambda seen: seen["step"] in steps, timeout, f"arrivo a {steps}")
        time.sleep(TURN)
        return page

    # ------------------------------------------------------------ the hands

    def lower(self, target, step):
        """Presses «Abbassa» until another step would go under the target (mm above the paper)."""
        for _ in range(60):
            height = self.printer.height
            if height - step < target - 0.001:
                return
            self.window.press("BtnWizardLower")
            self.wait_for_move(height)
        raise TimeoutError(f"dopo 60 passi la penna è a {self.printer.height} mm")

    def wait_for_move(self, height):
        end = time.time() + 10
        while abs(self.printer.height - height) < 0.01:
            if time.time() > end:
                raise TimeoutError(f"la penna non si muove da {height} mm: {self.look()}")
            time.sleep(0.02)
        self.window.wait_until(lambda state: state["activity"] == "null", 20, "fine del passo")

    def touch_paper(self):
        self.lower(0, 0.1)
        with self.printer.lock:
            self.printer.real[2] = 0.0  # The steps are of 0.1 mm, and the paper is where the last one ends

    def obey(self, page):
        """What the page asks to do on the printer, without its buttons."""
        step = page["step"]
        if step in self.acts:
            self.acts[step]()
        elif step in ("TakePenOff", "PutPenAway"):
            self.printer.pen_mounted = False
        elif step in ("MountPen", "SwapPen"):
            self.printer.pen_mounted = True
        elif step == "LowerFar":
            self.lower(5, 10)
        elif step == "LowerNear":
            self.lower(0.5, 1)
        elif step == "LowerTouch":
            self.touch_paper()
        elif step == "PressMore" and not any(choice["isChosen"] for choice in page["choices"]):
            self.press("Ho il portapenna elastico")

    # ------------------------------------------------------------ going on

    def press(self, name):
        """One of the answers, or a button of the page."""
        time.sleep(TURN)
        self.window.press(name)
        time.sleep(0.05)

    def tick(self, page):
        for check in page["checks"]:
            if not check["isTicked"]:
                self.window.press(check["text"])

    def turn(self, timeout=90, ends=()):
        """One page: waits until it can be left, does what it says and leaves it, unless it is one of the `ends`. Gives the page as
        it was at the beginning."""
        def is_ready(page):
            has_something_to_do = page["checks"] or page["choices"] or page["step"] in self.acts
            return page["step"] in ends or page["canGoOn"] or (has_something_to_do and not page["isObstacle"])

        page = self.wait_until(is_ready, timeout, "si può andare avanti")
        self.note(page)
        if page["step"] in ends:
            return page
        current = page
        names = self.answers.get(page["step"])
        if names and not page["isObstacle"]:
            name = names.pop(0)
            is_act = next(choice for choice in page["choices"] if choice["name"] == name)["isChosen"] is None
            self.press(name)
            current = self.wait_until(
                lambda seen: seen["step"] != page["step"] or seen["canGoOn"] or seen["checks"], timeout, "risposta")
            if is_act or current["step"] != page["step"]:
                return page  # That was all there was to do
        if not current["isObstacle"]:
            self.obey(current)
        self.tick(current)
        ready = self.wait_until(lambda seen: seen["canGoOn"] or seen["step"] != page["step"], timeout, "pronto")
        if ready["step"] == page["step"]:  # Otherwise it has gone on by itself
            self.press("BtnWizardNext")
        return page

    def note(self, page):
        last = self.pages[-1] if self.pages else {"step": "", "title": ""}
        if (last["step"], last["title"]) == (page["step"], page["title"]):
            return
        self.pages.append(page)
        if self.picture:
            time.sleep(0.1)
            self.picture(len(self.pages), page["step"])

    def walk(self, *ends, limit=140, timeout=90):
        """Goes on until one of these steps, which is not made."""
        for _ in range(limit):
            page = self.turn(timeout, ends)
            if page["step"] in ends:
                return page
            before = (page["step"], page["title"])
            self.wait_until(
                lambda seen: (seen["step"], seen["title"]) != before or seen["canGoOn"] or seen["checks"], timeout, f"dopo {before}")
        raise TimeoutError(f"dopo {limit} pagine non è arrivato a {ends}: {self.steps[-12:]}")
