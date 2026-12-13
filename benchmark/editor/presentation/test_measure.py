import unittest

from measure import compare, distribution, include_viewports, measure


class DisplayMeasurementTests(unittest.TestCase):
    edges = [
        ("frame", 0, 0, 0, 30),
        ("key", 10_000_000, 1),
        ("frame", 5_000_000, 0, 0, 40),  # Late callback for a previously displayed frame.
        ("frame", 20_000_000, 0, 0, 40),  # Same visible frame.
        ("frame", 30_000_000, 255, 0, 50),
        ("key", 50_000_000, 0),
        ("frame", 60_000_000, 0, 0, 60),
    ]
    switch = [
        ("edit", 70_000_000),
        ("frame", 80_000_000, 0, 0, 70),
        ("frame", 90_000_000, 0, 0, 0),
        ("frame", 110_000_000, 0, 255, 80),
    ]

    def test_measures_visible_changes_and_separate_handoff_boundaries(self):
        result = measure(self.edges + self.switch, play=True)
        self.assertEqual(result["downMs"]["median"], 20)
        self.assertEqual(result["upMs"]["median"], 10)
        self.assertEqual(result["visibleGapMs"]["n"], 2)
        self.assertEqual(result["visibleHandoffGapMs"], 30)
        self.assertEqual(result["saveToVisibleMs"], 40)
        self.assertEqual(result["invalidSwitchFrames"], 1)
        self.assertEqual(distribution(list(range(1, 21)))["p95"], 19)

    def test_rejects_missing_responses_and_unexpected_revisions(self):
        for events in [self.edges[:-1], self.edges, self.edges + self.switch[1:]]:
            with self.subTest(events=events), self.assertRaises(ValueError):
                measure(events, play=True)
        with self.assertRaises(ValueError):
            measure(self.edges[:4] + self.edges[5:], play=False)

    def test_pairs_only_equal_viewports_and_distinguishes_model_from_display(self):
        player = measure(self.edges, play=False)
        play = measure(self.edges + self.switch, play=True)
        model = [("viewport", 1, 640, 360, 1, 1000)]
        include_viewports(player, model, play=False)
        include_viewports(play, model + [
            ("viewport", 2, 640, 360, 88, 1000),
            ("last", 1, 640, 360, 77, 1000),
        ], play=True)
        self.assertEqual(play["modelHandoffGapMs"], 11)
        self.assertEqual(compare(player, play)["extraDownP95Ms"], 0)
        include_viewports(player, [("viewport", 3, 1280, 720, 1, 1000)], play=False)
        with self.assertRaises(ValueError):
            compare(player, play)
