"""Local-only Pronunciada adapter. Audio/text arrive over stdin, never argv."""
import base64
import json
import os
import tempfile
import sys

def main():
    import pronunciada
    from pronunciada.compat.azure import to_azure
    request = json.load(sys.stdin)
    text = request['text'].strip()
    audio = base64.b64decode(request['audio'], validate=True)
    if not text or len(text) > 1500 or not 3244 <= len(audio) <= 960044:
        raise ValueError('Invalid recording')
    path = None
    try:
        with tempfile.NamedTemporaryFile(suffix='.wav', delete=False) as file:
            path = file.name
            file.write(audio)
        language = request.get('language', 'en').lower().replace('_', '-').split('-')[0]
        if language not in {'en', 'de', 'ja', 'zh', 'ko'}:
            raise ValueError('Unsupported pronunciation language')
        result = pronunciada.score(path, text, lang=language)
        from pronunciada.tips import tips
        items = result.coaching(sensitivity='balanced')
        document = to_azure(result, coaching_items=items)
        document['Details'] = {
            'tips': [t['text'] for t in tips(items, 4, result)],
            'warnings': result.warnings,
            'words': [{'word': w.text, 'stress': w.stress_prob,
                       'tone_prob': w.tone_prob, 'length_prob': w.length_prob,
                       'syllables': [{'text': s.text, 'tone_expected': s.tone_expected,
                                      'tone_heard': s.tone_heard, 'tone_prob': s.tone_prob}
                                     for s in w.syllables],
                       'phones': [{'ipa': p.ipa, 'heard': p.heard, 'prob': p.prob} for p in w.phones]}
                      for w in result.words],
        }
        json.dump(document, sys.stdout, ensure_ascii=True)
    finally:
        if path:
            os.unlink(path)

if __name__ == '__main__':
    main()
