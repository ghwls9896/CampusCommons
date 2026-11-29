import importlib.util
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))


class QEVContractTests(unittest.TestCase):
    def backend(self):
        self.assertIsNotNone(importlib.util.find_spec('qev_backend'), 'QEV backend is missing')
        import qev_backend
        return qev_backend

    def test_request_includes_drowsiness_as_the_fifth_activity_choice(self):
        request = self.backend().build_request()
        self.assertEqual(set(request['questions']), {'activity'})
        question = request['questions']['activity']
        self.assertEqual(question['type'], 'choice')
        self.assertEqual(set(question['criteria']), {'studying', 'phone', 'other', 'away', 'drowsy'})

    def test_occupancy_and_pose_routing(self):
        backend = self.backend()
        self.assertEqual(backend.camera_scores({'occupancy': {'empty': .97}}.__getitem__, False)['away'], .97)
        resting = {'activity': dict(studying=.57, phone=.04, drowsy=.35, other=.04),
                   'posture': {'rest': .94}}
        scores = backend.camera_scores(resting.__getitem__, True)
        self.assertEqual(max(scores, key=scores.get), 'drowsy')
        self.assertAlmostEqual(sum(scores.values()), 1)
        reading = {**resting, 'posture': {'rest': .12}}
        scores = backend.camera_scores(reading.__getitem__, True)
        self.assertEqual(max(scores, key=scores.get), 'studying')
        partial = {'occupancy': {'empty': .5}, 'full': dict(studying=.8, phone=.03, other=.02, away=.1, drowsy=.05)}
        self.assertEqual(backend.camera_scores(partial.__getitem__, False), partial['full'])

    def test_phone_confirmation_needs_visible_use(self):
        backend = self.backend()
        uncertain = dict(studying=.6, phone=.24, other=.10, drowsy=.06)
        for handset, expected in ((.88,'phone'), (.20,'studying')):
            with self.subTest(handset=handset):
                answers = {'activity': uncertain, 'handset': {'handset': handset}}
                scores = backend.camera_scores(answers.__getitem__, True)
                self.assertEqual(max(scores, key=scores.get), expected)
                self.assertAlmostEqual(sum(scores.values()), 1)

    def test_scores_are_checked_before_an_activity_is_accepted(self):
        backend = self.backend()
        answer = {'choice': 'phone', 'probabilities': {
            'studying': .1, 'phone': .7, 'other': .1, 'away': .05, 'drowsy': .05}}
        self.assertEqual(backend.validate_answer(answer)['state'], 'phone')
        for change in ({'choice': 'unknown'}, {'choice': 'away'},
                       {'probabilities': {'phone': 1.}},
                       {'probabilities': {'studying': float('nan'), 'phone': .7, 'other': .1, 'away': .1, 'drowsy': .1}},
                       {'probabilities': {'studying': -.1, 'phone': .8, 'other': .1, 'away': .1, 'drowsy': .1}}):
            with self.subTest(change=change), self.assertRaises(ValueError):
                backend.validate_answer({**answer, **change})

    def test_drowsy_result_is_accepted_without_a_sixth_unknown_category(self):
        result = self.backend().validate_answer({'choice': 'other', 'abstained': True, 'probabilities': {
            'studying': .19, 'phone': .19, 'other': .24, 'away': .19, 'drowsy': .19}})
        self.assertEqual(result['state'], 'other')
        result = self.backend().validate_answer({'choice': 'drowsy', 'probabilities': {
            'studying': .1, 'phone': .05, 'other': .1, 'away': .05, 'drowsy': .7}})
        self.assertEqual(result['state'], 'drowsy')
        with self.assertRaises(ValueError):
            self.backend().validate_answer({'choice': 'studying', 'probabilities': {
                'studying': .7, 'phone': .1, 'other': .1, 'away': .1}})


if __name__ == '__main__':
    unittest.main()
