import io
import json
import unittest
import zipfile

from verify_do168_review_archive import INVENTORY, digest, verified_files

DRAFT = 'c31a4fdb16a5dea6df91f22fdb15da2956da4fbe'


def fixture(entries, *, hashes=None, mode=0o100644):
    data = io.BytesIO()
    inventory = dict(stage='review-only', scope='chat-sdd-pilot', deploymentDraft=DRAFT,
                     files={name: digest(content) for name, content in entries} if hashes is None else hashes)
    with zipfile.ZipFile(data, 'w') as archive:
        for name, content in [*entries, (INVENTORY, json.dumps(inventory).encode())]:
            entry = zipfile.ZipInfo(name)
            entry.create_system = 3
            entry.external_attr = mode << 16
            archive.writestr(entry, content)
    return data.getvalue()


class TestArchive(unittest.TestCase):
    def test_digest_from_review_is_required_even_for_consistent_inventory(self):
        entries = [('REVIEW-ONLY/base.json', b'{}')]
        blob = fixture(entries)
        self.assertEqual(verified_files(blob, digest(blob), DRAFT), dict(entries))
        with self.assertRaisesRegex(ValueError, 'archive hash'):
            verified_files(blob, '0'*64, DRAFT)
        with self.assertRaisesRegex(ValueError, 'wrong review stage'):
            verified_files(blob, digest(blob), '0'*40)

    def test_rejects_case_collision_traversal_and_nonregular_members(self):
        blobs = [fixture([('REVIEW-ONLY/A.json', b'{}'), ('REVIEW-ONLY/a.json', b'{}')]),
                 fixture([('REVIEW-ONLY/../outside.txt', b'fixture')]),
                 fixture([('REVIEW-ONLY/AUX.txt', b'fixture')]),
                 fixture([('REVIEW-ONLY/base.json', b'fixture')], mode=0o120777)]
        for blob in blobs:
            with self.assertRaises(ValueError):
                verified_files(blob, digest(blob), DRAFT)

    def test_rejects_uninventoried_member_or_wrong_member_digest(self):
        name = 'REVIEW-ONLY/base.json'
        for hashes, reason in (({}, 'inventory does not match'), ({name: '0'*64}, 'member hash')):
            blob = fixture([(name, b'{}')], hashes=hashes)
            with self.assertRaisesRegex(ValueError, reason):
                verified_files(blob, digest(blob), DRAFT)
