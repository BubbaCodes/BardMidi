import json

import pytest

from bardmidi.cli import main
from bardmidi.importers import read_midi, read_song

np = pytest.importorskip("numpy")
sf = pytest.importorskip("soundfile")
pytest.importorskip("librosa")


def test_synthesized_audio_converts_to_expected_melody(tmp_path, capsys):
    sample_rate = 22050
    parts = [np.zeros(int(sample_rate * 0.15))]
    for pitch in [60, 64, 67]:
        time = np.arange(int(sample_rate * 0.65)) / sample_rate
        tone = 0.4 * np.sin(2 * np.pi * 440 * 2 ** ((pitch - 69) / 12) * time)
        tone *= np.minimum(time / 0.02, 1) * np.minimum((0.65 - time) / 0.02, 1)
        parts.extend([tone, np.zeros(int(sample_rate * 0.15))])
    source = tmp_path / "original-melody.wav"
    output = tmp_path / "melody.mid"
    sf.write(source, np.concatenate(parts), sample_rate)
    assert main(["convert", str(source), "--instrument", "piano", "--output", str(output)]) == 0
    response = json.loads(capsys.readouterr().out)
    notes = sorted(read_midi(output).notes, key=lambda n: n.start)
    assert [note.pitch for note in notes] == [60, 64, 67]
    assert response["statistics"]["output_notes"] == 3
    for note, expected_start in zip(notes, [0.15, 0.95, 1.75]):
        assert note.start == pytest.approx(expected_start, abs=0.08)
        assert 0.45 <= note.end - note.start <= 0.8
    assert any("monophonic" in warning for warning in response["warnings"])


def test_silent_audio_reports_failure_without_output(tmp_path, capsys):
    source = tmp_path / "silence.wav"
    output = tmp_path / "silence.mid"
    sf.write(source, np.zeros(22050), 22050)
    assert main(["convert", str(source), "--instrument", "harp", "--output", str(output)]) == 2
    assert json.loads(capsys.readouterr().out)["status"] == "error"
    assert not output.exists()


def test_corrupt_audio_reports_decoder_error(tmp_path):
    path = tmp_path / "corrupt.wav"
    path.write_bytes(b"invalid audio")
    with pytest.raises(ValueError, match="Cannot decode audio"):
        read_song(path)
