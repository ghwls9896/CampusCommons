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

    def test_handset_check_refines_an_ambiguous_pose_without_changing_score_total(self):
        from unittest.mock import Mock
        backend = self.backend().QEVBackend.__new__(self.backend().QEVBackend)
        backend.classify_with = Mock(side_effect=[
            dict(state='other', seconds=.5, probabilities=dict(paper=.1, screen=.1, phone=.2, other=.5, drowsy=.05, away=.05)),
            dict(seconds=.4, probabilities=dict(handset=.9, unused=.1))])
        result = backend.classify_pose(b'fixture')
        self.assertEqual(result['state'], 'phone')
        self.assertAlmostEqual(sum(result['probabilities'].values()), 1)
        self.assertAlmostEqual(result['probabilities']['phone'], .9)

    def test_uncertain_empty_seat_uses_foreground_occupancy(self):
        from unittest.mock import Mock
        backend = self.backend().QEVBackend.__new__(self.backend().QEVBackend)
        backend.classify_with = Mock(side_effect=[
            dict(state='away', seconds=.4, probabilities=dict(paper=.1, screen=.15, phone=.05, other=.15, drowsy=.15, away=.4)),
            dict(seconds=.2, probabilities=dict(empty=.86, occupied=.10, rest=.02, handset=.02))])
        result = backend.classify_pose(b'fixture')
        self.assertEqual(result['state'], 'away')
        self.assertAlmostEqual(result['confidence'], .86)
        self.assertAlmostEqual(sum(result['probabilities'].values()), 1)

    def test_sleep_requires_presence_and_confirmed_rest(self):
        from unittest.mock import Mock, patch
        from screen_study import combine
        module = self.backend()
        backend = module.QEVBackend.__new__(module.QEVBackend)
        initial = dict(paper=.04, screen=.08, phone=.01, other=.02, drowsy=.83, away=.02)
        for present, eyes, check, expected in [
                (False, False, dict(empty=.89, occupied=.05, rest=.05, handset=.01), 'away'),
                (True, True, dict(rest=.91, reading=.03, awake=.06), 'screen'),
                (True, False, dict(rest=.52, reading=.20, awake=.28), 'screen'),
                (True, False, dict(rest=.88, reading=.04, awake=.08), 'drowsy')]:
            with self.subTest(expected=expected), patch.object(module, 'camera_evidence',
                    return_value=dict(person=present, eyesOpen=eyes)):
                backend.classify_with = Mock(side_effect=[
                    dict(state='drowsy', seconds=.4, probabilities=initial),
                    dict(seconds=.2, probabilities=check)])
                result = backend.classify_pose(b'fixture')
                self.assertEqual(result['state'], expected)
                self.assertAlmostEqual(sum(result['probabilities'].values()), 1)
                if expected == 'screen':
                    scores = result['probabilities']
                    self.assertFalse(combine(scores, 'unknown')['observed'])
                    self.assertEqual(combine(scores, 'study')['state'], 'studying')
                    self.assertEqual(combine(scores, 'other')['state'], 'other')

    def test_hidden_face_does_not_override_handset_or_rest(self):
        from unittest.mock import Mock, patch
        module = self.backend()
        backend = module.QEVBackend.__new__(module.QEVBackend)
        for state in ('phone', 'drowsy'):
            scores = dict(away=.2, paper=.02, screen=.02, other=.02, phone=.02, drowsy=.02)
            scores[state] += .70
            replies = [
                dict(state=state, seconds=.2, probabilities=scores),
                dict(seconds=.2, probabilities=dict(empty=.49, handset=.2, rest=.2, occupied=.11)),
                dict(seconds=.2, probabilities=dict(reading=.02, rest=.92, awake=.06))]
            with patch.object(module, 'camera_evidence', return_value=dict(person=False)):
                backend.classify_with = Mock(side_effect=replies)
                self.assertEqual(backend.classify_pose(b'fixture')['state'], state)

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
