"""Parse observation times consistently on Python 3.10 and later."""

from datetime import datetime, timedelta


def observed_utc(value):
    # Python 3.10's fromisoformat does not accept a trailing RFC 3339 Z.
    if value.endswith('Z'):
        value = value[:-1] + '+00:00'
    result = datetime.fromisoformat(value)
    if result.utcoffset() != timedelta(0):
        raise ValueError('capture time must explicitly be UTC')
    return result
