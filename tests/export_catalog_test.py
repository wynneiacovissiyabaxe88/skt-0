import sys,unittest,json
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'scripts'))
import export_catalog as e
class CatalogueTests(unittest.TestCase):
 def test_episode_identity_and_unknown_rating(self):
  row=e.csfd({'url':'https://www.csfd.cz/film/10-series/30-episode/prehled/'},'''<div class="film-series-content"><a href="/film/10-series/prehled/">Series</a><a href="/film/10-series/20-season/prehled/">Season</a></div><h1>Episode (S02E03)</h1><span class="type">(epizoda)</span><div class="film-rating-average">?</div>''')
  self.assertEqual((row['id'],row['parent_id'],row['series_id'],row['season'],row['episode']),(30,20,10,2,3));self.assertIsNone(row.get('rating'))
 def test_unquoted_link_and_collection(self):
  body='''Kategória:</td><td><a href=?category=16>Seriál</a><meta property="og:title" content="Show"><span itemprop="datePublished">2026-01-02</span><a itemprop="sameAs" href=https://www.csfd.cz/film/10-show/>x</a><a href="https://www.csfd.cz/film/10-show/30-episode/">ep</a><span>(Seed: 17, Leech: 0)</span><div id="files"><tr><td>Show.S01E01.mp4</td><td>1 GB</td><tr><td>cover.jpg</td><td>1 KB</td></div>'''
  row=e.skt({'url':'https://sktorrent.eu/torrent/details.php?id='+'a'*40},body)
  self.assertEqual((row['seeds'],row['leeches']),(17,0));self.assertEqual(row['csfd_ids'],[10]);self.assertEqual(row['other_csfd_ids'],[30]);self.assertEqual(len(row['files']),1)
 def test_failed_removed_and_out_of_scope(self):
  for extra,expected in [({'success':False},'failed'),({'removedFromSitemapAt':'2026-01-01'},'removed')]:
   raw=('<!-- report-metadata: '+json.dumps({'success':True,'status':200,**extra})+' -->\n<html>x</html>').encode();self.assertEqual(e.metadata(raw)[2],expected)
  self.assertIsNone(e.csfd({'url':'https://www.csfd.cz/tvurce/1-person/'},'<h1>Person</h1>'))
if __name__=='__main__':unittest.main()
